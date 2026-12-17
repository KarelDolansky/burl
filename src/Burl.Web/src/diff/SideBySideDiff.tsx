import { useEffect, useMemo, useRef, useState } from 'react';
import type { Preferences } from '../api/settings';
import { useColorScheme } from '../app/useColorScheme';
import { monacoThemeName } from '../theme/monacoTheme';
import { applyCollapsedRegions } from './collapsedRegions';
import {
  highlightMode,
  positionAtScrollTop,
  scrollTopForPosition,
  sideDecorations,
  topOfLine,
} from './editorTools';
import {
  hunkKind,
  hunkRanges,
  mapLine,
  unchangedRegions,
  type DiffSide,
  type Hunk,
  type HunkKind,
  type HunkRanges,
} from './hunks';
import { createDiffModel, forgetModel, monaco } from './monaco';
import { revertHunk } from './revert';
import { splitLines } from './unified';
import { useDiffEditor, type Editor } from './useDiffEditor';

export interface DiffEditorsProps {
  path: string;
  oldPath: string;
  oldText: string;
  newText: string;
  hunks: Hunk[];
  preferences: Preferences;
  /** The change to scroll to; a new object reveals it again. */
  reveal: { index: number } | null;
  /** Called with F7 (`1`) and Shift+F7 (`-1`) while an editor has focus. */
  onNavigate: (direction: 1 | -1) => void;
  /** The new side can be edited; `newText` then follows the edits and only other changes replace the text. */
  editable?: boolean;
  /** Receives the new side's text after each edit. */
  onChange?: (text: string) => void;
  /** Hunks that define the collapsed regions, when they differ from `hunks` (an edit in progress). */
  collapseHunks?: Hunk[];
  /** `hunks` describe the new side's current text, so each ribbon offers an arrow that reverts its hunk. */
  revertable?: boolean;
}

const gutterWidth = 56;
const arrowSize = 16;
const ribbonClass = { added: 'fill-add-strong', deleted: 'fill-del-strong', modified: 'fill-mod-strong' };

interface Models {
  old: monaco.editor.ITextModel;
  new: monaco.editor.ITextModel;
}

function ribbonPath(oldTop: number, oldBottom: number, newTop: number, newBottom: number): string {
  const middle = String(gutterWidth / 2);
  const right = String(gutterWidth);
  return (
    `M0,${String(oldTop)} C${middle},${String(oldTop)} ${middle},${String(newTop)} ${right},${String(newTop)} ` +
    `L${right},${String(newBottom)} C${middle},${String(newBottom)} ${middle},${String(oldBottom)} 0,${String(oldBottom)} Z`
  );
}

interface Ribbon {
  key: number;
  d: string;
  kind: HunkKind;
  /** Middle of the old side's lines, in gutter coordinates. */
  oldMiddle: number;
}

/** The ribbons of the hunks that are at least partly inside the editors' visible range. */
function measureRibbons(oldEditor: Editor, newEditor: Editor, hunks: Hunk[], ranges: HunkRanges[]): Ribbon[] {
  if (oldEditor.getModel() === null || newEditor.getModel() === null) {
    return [];
  }
  const oldScroll = oldEditor.getScrollTop();
  const newScroll = newEditor.getScrollTop();
  const height = Math.max(oldEditor.getLayoutInfo().height, newEditor.getLayoutInfo().height);
  return hunks.flatMap((hunk, index) => {
    const range = ranges[index];
    if (range === undefined) {
      return [];
    }
    const oldTop = topOfLine(oldEditor, range.oldStart) - oldScroll;
    const oldBottom = topOfLine(oldEditor, range.oldEnd) - oldScroll;
    const newTop = topOfLine(newEditor, range.newStart) - newScroll;
    const newBottom = topOfLine(newEditor, range.newEnd) - newScroll;
    if (Math.max(oldBottom, newBottom) < 0 || Math.min(oldTop, newTop) > height) {
      return [];
    }
    return [
      {
        key: index,
        d: ribbonPath(oldTop, oldBottom, newTop, newBottom),
        kind: hunkKind(hunk),
        oldMiddle: (oldTop + oldBottom) / 2,
      },
    ];
  });
}

/** Two editors with ribbons between them; scrolling one scrolls the other through the hunk mapping (4.9). */
export function SideBySideDiff({
  path,
  oldPath,
  oldText,
  newText,
  hunks,
  preferences,
  reveal,
  onNavigate,
  editable = false,
  onChange,
  collapseHunks = hunks,
  revertable = false,
}: DiffEditorsProps) {
  const scheme = useColorScheme();
  const navigate = useRef(onNavigate);
  const change = useRef(onChange);
  const latestNewText = useRef(newText);
  useEffect(() => {
    navigate.current = onNavigate;
    change.current = onChange;
    latestNewText.current = newText;
  });
  // While editing, the model owns the text: typing must not recreate it.
  const newModelKey = editable ? null : newText;
  const [oldEditor, oldRef] = useDiffEditor(navigate);
  const [newEditor, newRef] = useDiffEditor(navigate);
  const models = useRef<Models | null>(null);
  const externalText = useRef<(() => void) | null>(null);
  const [ribbons, setRibbons] = useState<Ribbon[]>([]);
  const ranges = useMemo(() => hunks.map(hunkRanges), [hunks]);
  const oldLines = useMemo(() => splitLines(oldText), [oldText]);
  const newLines = useMemo(() => splitLines(newText), [newText]);
  const regions = useMemo(
    () => unchangedRegions(collapseHunks, oldLines.length, preferences.contextLines),
    [collapseHunks, oldLines.length, preferences.contextLines],
  );
  const { syntaxHighlighting, highlight, wordWrap, syncScroll, collapseUnchanged } = preferences;

  useEffect(() => {
    monaco.editor.setTheme(monacoThemeName[scheme]);
  }, [scheme]);

  useEffect(() => {
    for (const editor of [oldEditor, newEditor]) {
      editor?.updateOptions({ wordWrap: wordWrap ? 'on' : 'off' });
    }
  }, [oldEditor, newEditor, wordWrap]);

  useEffect(() => {
    newEditor?.updateOptions({ readOnly: !editable });
  }, [newEditor, editable]);

  // Models of the current file. The effects below list the same inputs, so they run again after this one.
  useEffect(() => {
    if (oldEditor === null || newEditor === null) {
      return;
    }
    const created = {
      old: createDiffModel(oldText, oldPath, 'old', syntaxHighlighting),
      new: createDiffModel(latestNewText.current, path, 'new', syntaxHighlighting),
    };
    oldEditor.setModel(created.old);
    newEditor.setModel(created.new);
    models.current = created;
    return () => {
      models.current = null;
      oldEditor.setModel(null);
      newEditor.setModel(null);
      forgetModel(created.old);
      forgetModel(created.new);
    };
  }, [oldEditor, newEditor, oldText, newModelKey, path, oldPath, syntaxHighlighting]);

  // Edits go out through onChange; a text that did not come from the editor (reload from disk) replaces the model's.
  useEffect(() => {
    const model = models.current?.new;
    if (!editable || model === undefined) {
      return;
    }
    // The text the model was created from or last sent; Monaco may have normalised its line breaks.
    let emitted = latestNewText.current;
    let applying = false;
    const subscription = model.onDidChangeContent(() => {
      if (!applying) {
        emitted = model.getValue();
        change.current?.(emitted);
      }
    });
    const replaceIfForeign = () => {
      if (latestNewText.current !== emitted) {
        applying = true;
        model.setValue(latestNewText.current);
        applying = false;
        emitted = latestNewText.current;
      }
    };
    externalText.current = replaceIfForeign;
    return () => {
      externalText.current = null;
      subscription.dispose();
    };
  }, [editable, oldEditor, newEditor, oldText, newModelKey, path, oldPath, syntaxHighlighting]);

  useEffect(() => {
    externalText.current?.();
  }, [newText]);

  useEffect(() => {
    if (oldEditor === null || newEditor === null || models.current === null) {
      return;
    }
    const mode = highlightMode(highlight);
    const oldDecorations = oldEditor.createDecorationsCollection(
      sideDecorations('old', hunks, oldLines, newLines, mode),
    );
    const newDecorations = newEditor.createDecorationsCollection(
      sideDecorations('new', hunks, oldLines, newLines, mode),
    );
    return () => {
      oldDecorations.clear();
      newDecorations.clear();
    };
  }, [
    oldEditor,
    newEditor,
    oldText,
    newText,
    path,
    oldPath,
    syntaxHighlighting,
    hunks,
    oldLines,
    newLines,
    highlight,
  ]);

  useEffect(() => {
    const current = models.current;
    if (oldEditor === null || newEditor === null || current === null) {
      return;
    }
    const fold = (side: DiffSide) =>
      regions.map((region) => {
        const start = side === 'old' ? region.oldStart : region.newStart;
        return { foldStart: start > 1 ? start - 1 : start, foldEnd: start + region.length - 1 };
      });
    return applyCollapsedRegions(
      [
        { editor: oldEditor, model: current.old, regions: fold('old') },
        { editor: newEditor, model: current.new, regions: fold('new') },
      ],
      collapseUnchanged,
    );
  }, [
    oldEditor,
    newEditor,
    oldText,
    newModelKey,
    path,
    oldPath,
    syntaxHighlighting,
    regions,
    collapseUnchanged,
  ]);

  // Scroll synchronisation and ribbon redraws.
  useEffect(() => {
    if (oldEditor === null || newEditor === null) {
      return;
    }
    let ignore: Editor | null = null;
    let scheduled = 0;
    const redraw = () => {
      if (scheduled === 0) {
        scheduled = requestAnimationFrame(() => {
          scheduled = 0;
          setRibbons(measureRibbons(oldEditor, newEditor, hunks, ranges));
        });
      }
    };
    const follow = (source: Editor, target: Editor, from: DiffSide) => (event: monaco.IScrollEvent) => {
      redraw();
      if (!event.scrollTopChanged || !syncScroll) {
        return;
      }
      if (ignore === source) {
        ignore = null;
        return;
      }
      const scrollTop = scrollTopForPosition(target, mapLine(ranges, positionAtScrollTop(source), from));
      if (Math.abs(target.getScrollTop() - scrollTop) >= 0.5) {
        ignore = target;
        target.setScrollTop(scrollTop);
      }
    };
    const subscriptions = [
      oldEditor.onDidScrollChange(follow(oldEditor, newEditor, 'old')),
      newEditor.onDidScrollChange(follow(newEditor, oldEditor, 'new')),
      ...[oldEditor, newEditor].flatMap((editor) => [
        editor.onDidLayoutChange(redraw),
        editor.onDidChangeHiddenAreas(redraw),
        editor.onDidChangeModel(redraw),
      ]),
    ];
    redraw();
    return () => {
      cancelAnimationFrame(scheduled);
      subscriptions.forEach((subscription) => {
        subscription.dispose();
      });
    };
  }, [oldEditor, newEditor, hunks, ranges, syncScroll]);

  useEffect(() => {
    const range = reveal === null ? undefined : ranges[reveal.index];
    if (oldEditor === null || newEditor === null || range === undefined) {
      return;
    }
    const onNewSide = range.newEnd > range.newStart || range.oldEnd === range.oldStart;
    const [primary, other] = onNewSide ? [newEditor, oldEditor] : [oldEditor, newEditor];
    const clamp = (editor: Editor, line: number) =>
      Math.max(1, Math.min(line, editor.getModel()?.getLineCount() ?? 1));
    const line = clamp(primary, onNewSide ? range.newStart : range.oldStart);
    primary.revealLineInCenter(line);
    primary.setPosition({ lineNumber: line, column: 1 });
    if (!syncScroll) {
      other.revealLineInCenter(clamp(other, onNewSide ? range.oldStart : range.newStart));
    }
  }, [reveal, ranges, oldEditor, newEditor, syncScroll]);

  // An ordinary edit with undo stops around it, so Ctrl+Z restores the reverted lines.
  const revert = (index: number) => {
    const hunk = hunks[index];
    const model = models.current?.new;
    if (hunk === undefined || model === undefined || newEditor === null) {
      return;
    }
    const replacement = revertHunk(hunk, oldText, model.getValue(), model.getEOL());
    const start = model.getPositionAt(replacement.start);
    const end = model.getPositionAt(replacement.end);
    const range = new monaco.Range(start.lineNumber, start.column, end.lineNumber, end.column);
    newEditor.pushUndoStop();
    newEditor.executeEdits('burl-revert', [{ range, text: replacement.text, forceMoveMarkers: true }]);
    newEditor.pushUndoStop();
    newEditor.setPosition(start);
    newEditor.focus();
  };
  const gutterHeight = newEditor?.getLayoutInfo().height ?? 0;

  return (
    <div className="flex min-h-0 flex-1" data-testid="side-by-side-diff">
      <div
        ref={oldRef}
        className={`min-w-0 flex-1 ${editable ? 'burl-readonly' : ''}`}
        data-testid="diff-old"
      />
      <div className="relative h-full shrink-0 overflow-hidden border-x border-border bg-panel">
        <svg
          width={gutterWidth}
          className="h-full"
          role="img"
          aria-label={`${String(hunks.length)} ${hunks.length === 1 ? 'change' : 'changes'}`}
          data-testid="diff-ribbons"
        >
          {ribbons.map((ribbon) => (
            <path
              key={ribbon.key}
              d={ribbon.d}
              className={`${ribbonClass[ribbon.kind]} opacity-80`}
              data-kind={ribbon.kind}
            />
          ))}
        </svg>
        {revertable &&
          ribbons.map((ribbon) => (
            <button
              key={ribbon.key}
              type="button"
              className="absolute left-0.5 flex items-center justify-center rounded-sm bg-bg text-xs leading-none text-text shadow-sm ring-1 ring-border hover:bg-hover focus-visible:outline-2 focus-visible:outline-focus"
              style={{
                width: arrowSize,
                height: arrowSize,
                top: Math.min(
                  Math.max(ribbon.oldMiddle - arrowSize / 2, 0),
                  Math.max(gutterHeight - arrowSize, 0),
                ),
              }}
              aria-label={`Revert change ${String(ribbon.key + 1)}`}
              title="Revert this change (Ctrl+Z undoes it)"
              onClick={() => {
                revert(ribbon.key);
              }}
            >
              »
            </button>
          ))}
      </div>
      <div
        ref={newRef}
        className="min-w-0 flex-1"
        data-testid="diff-new"
        data-editable={editable ? 'true' : undefined}
      />
    </div>
  );
}
