import { useEffect, useMemo, useRef, useState } from 'react';
import { useMonacoTheme } from './useMonacoTheme';
import type { Preferences } from '../api/settings';
import { useChangeHighlight } from './changeHighlight';
import { applyCollapsedRegions } from './collapsedRegions';
import {
  highlightMode,
  positionAtScrollTop,
  scrollTopForPosition,
  sideDecorations,
  trySetScrollTop,
} from './editorTools';
import { hunkRanges, mapLine, unchangedRegions, type DiffSide, type Hunk } from './hunks';
import { partsOfPairs } from './intraline';
import { keepView, restoreView, type KeptView } from './keptView';
import { selectedLineRange, selectionOnSide, stagingSymbol, type LineSelection } from './lineSelection';
import { createDiffModel, forgetModel, monaco } from './monaco';
import { revertHunk } from './revert';
import { RibbonGutter } from './RibbonGutter';
import { measureRibbons, type Ribbon } from './ribbons';
import { splitLines } from './unified';
import { useDiffEditor, type Editor } from './useDiffEditor';

export interface DiffEditorsProps {
  /** The file shown; a newer version of the same file keeps the cursor and the scroll position. */
  fileKey: string;
  path: string;
  oldPath: string;
  oldText: string;
  newText: string;
  hunks: Hunk[];
  preferences: Preferences;
  /** The change to scroll to, once; a new object reveals it again. */
  reveal: { index: number } | null;
  /** The new side can be edited; `newText` then follows the edits and only other changes replace the text. */
  editable?: boolean;
  /** Receives the new side's text after each edit. */
  onChange?: (text: string) => void;
  /** Hunks that define the collapsed regions, when they differ from `hunks` (an edit in progress); null: not known yet. */
  collapseHunks?: Hunk[] | null;
  /** `hunks` describe the new side's current text; while it is edited, each ribbon then offers to revert its hunk. */
  hunksCurrent?: boolean;
  /** Receives the changed lines the user selects; null when nothing is selected. */
  onSelectLines?: (selection: LineSelection | null) => void;
  /** Each ribbon offers a button that stages or unstages its hunk. */
  hunkStaging?: HunkStaging;
}

/** Staging or unstaging a whole hunk from its ribbon. */
export interface HunkStaging {
  verb: 'Stage' | 'Unstage';
  /** Why hunks cannot be staged now, or null. */
  disabledReason: string | null;
  onApply: (index: number) => void;
}

interface Models {
  old: monaco.editor.ITextModel | null;
  new: monaco.editor.ITextModel | null;
}

/** Two editors with ribbons between them; scrolling one scrolls the other through the hunk mapping (4.9). */
export function SideBySideDiff({
  fileKey,
  path,
  oldPath,
  oldText,
  newText,
  hunks,
  preferences,
  reveal,
  editable = false,
  onChange,
  collapseHunks = hunks,
  hunksCurrent = true,
  onSelectLines,
  hunkStaging,
}: DiffEditorsProps) {
  useMonacoTheme();
  const change = useRef(onChange);
  const latestNewText = useRef(newText);
  const selectLines = useRef(onSelectLines);
  const latestHunks = useRef(hunks);
  useEffect(() => {
    change.current = onChange;
    latestNewText.current = newText;
    selectLines.current = onSelectLines;
    latestHunks.current = hunks;
  });

  // While editing, the model owns the text: typing must not recreate it.
  const newModelKey = editable ? null : newText;
  const [oldEditor, oldRef] = useDiffEditor();
  const [newEditor, newRef] = useDiffEditor();
  const oldChanges = useChangeHighlight(oldEditor);
  const newChanges = useChangeHighlight(newEditor);

  useEffect(() => {
    const subscriptions = (
      [
        [oldEditor, 'old'],
        [newEditor, 'new'],
      ] as const
    ).map(([editor, side]) =>
      editor?.onDidChangeCursorSelection((event) => {
        const lines = selectedLineRange(event.selection);
        selectLines.current?.(
          lines === null ? null : selectionOnSide(latestHunks.current, side, lines[0], lines[1]),
        );
      }),
    );
    return () => {
      for (const subscription of subscriptions) {
        subscription?.dispose();
      }
    };
  }, [oldEditor, newEditor]);
  const models = useRef<Models>({ old: null, new: null });
  const keptViews = useRef<{ old: KeptView | null; new: KeptView | null }>({ old: null, new: null });
  const externalText = useRef<(() => void) | null>(null);
  const [ribbons, setRibbons] = useState<Ribbon[]>([]);
  const ranges = useMemo(() => hunks.map(hunkRanges), [hunks]);
  const oldLines = useMemo(() => splitLines(oldText), [oldText]);
  const newLines = useMemo(() => splitLines(newText), [newText]);
  const regions = useMemo(
    () =>
      collapseHunks === null
        ? []
        : unchangedRegions(collapseHunks, oldLines.length, preferences.contextLines),
    [collapseHunks, oldLines.length, preferences.contextLines],
  );
  const { syntaxHighlighting, highlight, wordWrap, syncScroll, collapseUnchanged } = preferences;

  useEffect(() => {
    for (const editor of [oldEditor, newEditor]) {
      editor?.updateOptions({ wordWrap: wordWrap ? 'on' : 'off' });
    }
  }, [oldEditor, newEditor, wordWrap]);

  useEffect(() => {
    newEditor?.updateOptions({ readOnly: !editable });
  }, [newEditor, editable]);

  // Models of the current file, one effect per side, so a new old side (a commit, a staged change) leaves the edit and
  // its undo history alone. The effects below list the same inputs, so they run again after these.
  useEffect(() => {
    if (oldEditor === null) {
      return;
    }
    const created = createDiffModel(oldText, oldPath, 'old', syntaxHighlighting);
    oldEditor.setModel(created);
    models.current.old = created;
    restoreView(oldEditor, fileKey, keptViews.current.old);
    const { current } = models;
    const { current: kept } = keptViews;
    return () => {
      kept.old = keepView(oldEditor, fileKey);
      current.old = null;
      oldEditor.setModel(null);
      forgetModel(created);
    };
  }, [oldEditor, oldText, oldPath, fileKey, syntaxHighlighting]);

  useEffect(() => {
    if (newEditor === null) {
      return;
    }
    const created = createDiffModel(latestNewText.current, path, 'new', syntaxHighlighting);
    newEditor.setModel(created);
    models.current.new = created;
    restoreView(newEditor, fileKey, keptViews.current.new);
    const { current } = models;
    const { current: kept } = keptViews;
    return () => {
      kept.new = keepView(newEditor, fileKey);
      current.new = null;
      newEditor.setModel(null);
      forgetModel(created);
    };
  }, [newEditor, newModelKey, path, fileKey, syntaxHighlighting]);

  // Edits go out through onChange; a text that did not come from the editor (reload from disk) replaces the model's.
  useEffect(() => {
    const model = models.current.new;
    if (!editable || model === null) {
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
  }, [editable, newEditor, newModelKey, path, fileKey, syntaxHighlighting]);

  useEffect(() => {
    externalText.current?.();
  }, [newText]);

  // Between an edit and its hunks, the decorations shown before move with the text.
  useEffect(() => {
    if (
      !hunksCurrent ||
      oldEditor === null ||
      newEditor === null ||
      models.current.old === null ||
      models.current.new === null
    ) {
      return;
    }
    const mode = highlightMode(highlight);
    const partsOf = partsOfPairs(oldLines, newLines, mode);
    oldChanges.current?.show(sideDecorations('old', hunks, partsOf, mode));
    newChanges.current?.show(sideDecorations('new', hunks, partsOf, mode));
  }, [
    oldEditor,
    newEditor,
    oldChanges,
    newChanges,
    oldText,
    newText,
    path,
    oldPath,
    fileKey,
    syntaxHighlighting,
    hunks,
    hunksCurrent,
    oldLines,
    newLines,
    highlight,
  ]);

  useEffect(() => {
    const { old: oldModel, new: newModel } = models.current;
    if (oldEditor === null || newEditor === null || oldModel === null || newModel === null) {
      return;
    }
    const fold = (side: DiffSide) =>
      regions.map((region) => {
        const start = side === 'old' ? region.oldStart : region.newStart;
        return { foldStart: start > 1 ? start - 1 : start, foldEnd: start + region.length - 1 };
      });
    const apply = () =>
      applyCollapsedRegions(
        [
          { editor: oldEditor, model: oldModel, regions: fold('old') },
          { editor: newEditor, model: newModel, regions: fold('new') },
        ],
        collapseUnchanged,
      );
    let release = apply();
    // Another text from the disk replaces the one the regions were marked in.
    const replaced = newModel.onDidChangeContent((event) => {
      if (event.isFlush) {
        release();
        release = apply();
      }
    });
    return () => {
      replaced.dispose();
      release();
    };
  }, [
    oldEditor,
    newEditor,
    oldText,
    newModelKey,
    path,
    oldPath,
    fileKey,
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
      // An editor without a model is between two versions of the file.
      if (!event.scrollTopChanged || !syncScroll || source.getModel() === null) {
        return;
      }
      if (ignore === source) {
        ignore = null;
        return;
      }
      const scrollTop = scrollTopForPosition(target, mapLine(ranges, positionAtScrollTop(source), from));
      if (Math.abs(target.getScrollTop() - scrollTop) >= 0.5) {
        ignore = target;
        if (!trySetScrollTop(target, scrollTop)) {
          ignore = null;
        }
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

  const revealed = useRef<DiffEditorsProps['reveal']>(null);
  useEffect(() => {
    if (oldEditor === null || newEditor === null || reveal === null || reveal === revealed.current) {
      return;
    }
    revealed.current = reveal;
    const range = ranges[reveal.index];
    if (range === undefined) {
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
    const model = models.current.new;
    if (hunk === undefined || model === null || newEditor === null) {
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
      <RibbonGutter
        ribbons={ribbons}
        hunkCount={hunks.length}
        height={gutterHeight}
        actions={[
          ...(editable && hunksCurrent
            ? [
                {
                  side: 'old' as const,
                  symbol: '»',
                  label: (index: number) => `Revert change ${String(index + 1)}`,
                  title: 'Revert this change (Ctrl+Z undoes it)',
                  disabledReason: () => null,
                  onApply: revert,
                },
              ]
            : []),
          ...(hunkStaging === undefined
            ? []
            : [
                {
                  side: 'new' as const,
                  symbol: stagingSymbol(hunkStaging.verb),
                  label: (index: number) => `${hunkStaging.verb} change ${String(index + 1)}`,
                  title: `${hunkStaging.verb} this change`,
                  disabledReason: () => hunkStaging.disabledReason,
                  onApply: hunkStaging.onApply,
                },
              ]),
        ]}
        testId="diff-ribbons"
      />
      <div
        ref={newRef}
        className="min-w-0 flex-1"
        data-testid="diff-new"
        data-editable={editable ? 'true' : undefined}
      />
    </div>
  );
}
