import { useEffect, useImperativeHandle, useMemo, useRef, useState, type Ref } from 'react';
import type { Preferences } from '../api/settings';
import { useChangeHighlight } from '../diff/changeHighlight';
import {
  highlightMode,
  positionAtScrollTop,
  scrollTopForPosition,
  sideDecorations,
  trySetScrollTop,
} from '../diff/editorTools';
import {
  hunkRanges,
  mapLine,
  noConflicts,
  type ConflictHunks,
  type DiffSide,
  type Hunk,
  type HunkRanges,
} from '../diff/hunks';
import { partsOfPairs } from '../diff/intraline';
import { createDiffModel, forgetModel, monaco } from '../diff/monaco';
import type { TextReplacement } from '../diff/revert';
import { RibbonGutter } from '../diff/RibbonGutter';
import { gutterWidth, measureRibbons, type Ribbon } from '../diff/ribbons';
import { splitLines } from '../diff/unified';
import { useDiffEditor, type Editor } from '../diff/useDiffEditor';
import { useMonacoTheme } from '../diff/useMonacoTheme';
import { sameContent } from './editBuffers';

/** A read-only text beside the result, with what differs between the two. */
export interface MergeSide {
  /** Names the pane's elements for tests (`merge-<name>`) and its editor model. */
  name: string;
  label: string;
  text: string;
  /** On the left the old side is this text and the new side the result; on the right the other way round. */
  hunks: readonly Hunk[];
  /** Which hunks are conflicts. */
  conflicts?: ConflictHunks;
  /** Copies a hunk into the result; null while the hunks do not describe the result as it is now. */
  take: {
    label: (index: number) => string;
    title: string;
    /** Why this hunk cannot be copied, or null. */
    disabledReason?: (index: number) => string | null;
    edit: (index: number, result: string, lineBreak: string) => TextReplacement | null;
  } | null;
}

export interface MergePanesHandle {
  /** Changes the result as one edit that Ctrl+Z undoes. */
  replace: (edit: (result: string, lineBreak: string) => TextReplacement | null) => void;
  /** Puts the cursor on a line of the result and shows it. */
  goToLine: (line: number) => void;
}

/** What the effects write to: the models of the three editors. */
interface Models {
  left: monaco.editor.ITextModel;
  result: monaco.editor.ITextModel;
  right: monaco.editor.ITextModel;
}

function goToLine(editor: Editor, line: number) {
  editor.setPosition({ lineNumber: line, column: 1 });
  editor.revealLineInCenter(line);
}

function applyEdit(editor: Editor, edit: (result: string, lineBreak: string) => TextReplacement | null) {
  const model = editor.getModel();
  const replacement = model === null ? null : edit(model.getValue(), model.getEOL());
  if (model === null || replacement === null) {
    return;
  }
  const start = model.getPositionAt(replacement.start);
  const end = model.getPositionAt(replacement.end);
  editor.pushUndoStop();
  editor.executeEdits('burl-merge', [
    {
      range: new monaco.Range(start.lineNumber, start.column, end.lineNumber, end.column),
      text: replacement.text,
      forceMoveMarkers: true,
    },
  ]);
  editor.pushUndoStop();
  editor.setPosition(start);
  editor.focus();
}

/**
 * Three editors side by side: a read-only text on each side of the result, which can be edited. The ribbons in the
 * gutters show what differs from the result, and their arrows copy it into the result.
 */
export function MergePanes({
  ref,
  path,
  left,
  right,
  result,
  resultLabel,
  initialLine,
  readOnly = false,
  preferences,
  onResultChange,
  onCursorLine,
}: {
  ref?: Ref<MergePanesHandle>;
  path: string;
  left: MergeSide;
  right: MergeSide;
  result: string;
  resultLabel: string;
  /** Where the result opens. */
  initialLine?: number;
  /** The result takes no input now, for example while it is saved. */
  readOnly?: boolean;
  preferences: Preferences;
  onResultChange: (text: string) => void;
  onCursorLine?: (line: number) => void;
}) {
  useMonacoTheme();
  const [leftEditor, leftRef] = useDiffEditor();
  const [resultEditor, resultRef] = useDiffEditor();
  const [rightEditor, rightRef] = useDiffEditor();
  const leftChanges = useChangeHighlight(leftEditor);
  const resultChanges = useChangeHighlight(resultEditor);
  const rightChanges = useChangeHighlight(rightEditor);
  const latest = useRef({ result, initialLine, onResultChange, onCursorLine });
  useEffect(() => {
    latest.current = { result, initialLine, onResultChange, onCursorLine };
  });

  const { syntaxHighlighting, highlight, syncScroll } = preferences;
  const { hunks: leftHunks, conflicts: leftConflicts = noConflicts } = left;
  const { hunks: rightHunks, conflicts: rightConflicts = noConflicts } = right;
  const leftRanges = useMemo(() => leftHunks.map(hunkRanges), [leftHunks]);
  const rightRanges = useMemo(() => rightHunks.map(hunkRanges), [rightHunks]);
  const [ribbons, setRibbons] = useState<{ left: Ribbon[]; right: Ribbon[] }>({ left: [], right: [] });
  const models = useRef<Models | null>(null);

  useImperativeHandle(
    ref,
    () => ({
      replace: (edit) => {
        if (resultEditor !== null) {
          applyEdit(resultEditor, edit);
        }
      },
      goToLine: (line) => {
        if (resultEditor !== null) {
          goToLine(resultEditor, line);
        }
      },
    }),
    [resultEditor],
  );

  useEffect(() => {
    for (const editor of [leftEditor, rightEditor]) {
      editor?.updateOptions({ readOnly: true });
    }
  }, [leftEditor, rightEditor]);

  useEffect(() => {
    resultEditor?.updateOptions({ readOnly });
  }, [resultEditor, readOnly]);

  const externalResult = useRef<(() => void) | null>(null);

  // The result's model lives as long as the view: its undo history holds the merge.
  useEffect(() => {
    if (leftEditor === null || resultEditor === null || rightEditor === null) {
      return;
    }
    const created: Models = {
      left: createDiffModel('', path, `merge-${left.name}`, syntaxHighlighting),
      result: createDiffModel(latest.current.result, path, 'merge-result', syntaxHighlighting),
      right: createDiffModel('', path, `merge-${right.name}`, syntaxHighlighting),
    };
    leftEditor.setModel(created.left);
    resultEditor.setModel(created.result);
    rightEditor.setModel(created.right);
    models.current = created;
    let applying = false;
    let emitted = latest.current.result;
    const subscriptions = [
      created.result.onDidChangeContent(() => {
        if (!applying) {
          emitted = created.result.getValue();
          latest.current.onResultChange(emitted);
        }
      }),
      resultEditor.onDidChangeCursorPosition((event) => {
        latest.current.onCursorLine?.(event.position.lineNumber);
      }),
    ];
    if (latest.current.initialLine !== undefined) {
      goToLine(resultEditor, latest.current.initialLine);
    }
    externalResult.current = () => {
      if (latest.current.result !== emitted) {
        applying = true;
        created.result.setValue(latest.current.result);
        applying = false;
        emitted = latest.current.result;
      }
    };
    return () => {
      externalResult.current = null;
      subscriptions.forEach((subscription) => {
        subscription.dispose();
      });
      models.current = null;
      leftEditor.setModel(null);
      resultEditor.setModel(null);
      rightEditor.setModel(null);
      forgetModel(created.left);
      forgetModel(created.result);
      forgetModel(created.right);
    };
  }, [leftEditor, resultEditor, rightEditor, path, left.name, right.name, syntaxHighlighting]);

  useEffect(() => {
    externalResult.current?.();
  }, [result]);

  useEffect(() => {
    const model = models.current?.left;
    if (model !== undefined && !sameContent(model.getValue(), left.text)) {
      model.setValue(left.text);
    }
  }, [left.text, left.name, right.name, leftEditor, resultEditor, rightEditor, path, syntaxHighlighting]);

  useEffect(() => {
    const model = models.current?.right;
    if (model !== undefined && !sameContent(model.getValue(), right.text)) {
      model.setValue(right.text);
    }
  }, [right.text, left.name, right.name, leftEditor, resultEditor, rightEditor, path, syntaxHighlighting]);

  // Both sides show what differs from the result; the result shows what differs from the left side.
  useEffect(() => {
    if (leftEditor === null || resultEditor === null || rightEditor === null || models.current === null) {
      return;
    }
    const mode = highlightMode(highlight);
    const leftLines = splitLines(left.text);
    const resultLines = splitLines(result);
    const rightLines = splitLines(right.text);
    const leftParts = partsOfPairs(leftLines, resultLines, mode);
    const rightParts = partsOfPairs(resultLines, rightLines, mode);
    leftChanges.current?.show(sideDecorations('old', leftHunks, leftParts, mode, leftConflicts));
    resultChanges.current?.show(sideDecorations('new', leftHunks, leftParts, mode, leftConflicts));
    rightChanges.current?.show(sideDecorations('new', rightHunks, rightParts, mode, rightConflicts));
  }, [
    leftEditor,
    resultEditor,
    rightEditor,
    leftChanges,
    resultChanges,
    rightChanges,
    left.name,
    left.text,
    result,
    right.name,
    right.text,
    leftHunks,
    rightHunks,
    leftConflicts,
    rightConflicts,
    highlight,
    path,
    syntaxHighlighting,
  ]);

  // The result leads the scroll position; both sides follow it through their hunks.
  useEffect(() => {
    if (leftEditor === null || resultEditor === null || rightEditor === null) {
      return;
    }
    const ignored = new Set<Editor>();
    let scheduled = 0;
    const redraw = () => {
      if (scheduled === 0) {
        scheduled = requestAnimationFrame(() => {
          scheduled = 0;
          setRibbons({
            left: measureRibbons(leftEditor, resultEditor, leftHunks, leftRanges, leftConflicts),
            right: measureRibbons(resultEditor, rightEditor, rightHunks, rightRanges, rightConflicts),
          });
        });
      }
    };
    const scrollTo = (editor: Editor, position: number) => {
      const top = scrollTopForPosition(editor, position);
      if (Math.abs(editor.getScrollTop() - top) >= 0.5) {
        ignored.add(editor);
        if (!trySetScrollTop(editor, top)) {
          ignored.delete(editor);
        }
      }
    };
    const resultPosition = (source: Editor): number => {
      const position = positionAtScrollTop(source);
      if (source === leftEditor) {
        return mapLine(leftRanges, position, 'old');
      }
      return source === rightEditor ? mapLine(rightRanges, position, 'new') : position;
    };
    const follow = (source: Editor) => (event: monaco.IScrollEvent) => {
      redraw();
      if (!event.scrollTopChanged || !syncScroll) {
        return;
      }
      if (ignored.delete(source)) {
        return;
      }
      const position = resultPosition(source);
      const sides: [Editor, readonly HunkRanges[], DiffSide][] = [
        [leftEditor, leftRanges, 'new'],
        [rightEditor, rightRanges, 'old'],
      ];
      if (source !== resultEditor) {
        scrollTo(resultEditor, position);
      }
      for (const [editor, ranges, from] of sides) {
        if (editor !== source) {
          scrollTo(editor, mapLine(ranges, position, from));
        }
      }
    };
    const subscriptions = [leftEditor, resultEditor, rightEditor].flatMap((editor) => [
      editor.onDidScrollChange(follow(editor)),
      editor.onDidLayoutChange(redraw),
      editor.onDidChangeModel(redraw),
      editor.onDidChangeModelContent(redraw),
    ]);
    redraw();
    return () => {
      cancelAnimationFrame(scheduled);
      subscriptions.forEach((subscription) => {
        subscription.dispose();
      });
    };
  }, [
    leftEditor,
    resultEditor,
    rightEditor,
    leftHunks,
    rightHunks,
    leftRanges,
    rightRanges,
    leftConflicts,
    rightConflicts,
    syncScroll,
  ]);

  const height = resultEditor?.getLayoutInfo().height ?? 0;
  const gutter = (side: MergeSide, position: 'left' | 'right') => {
    const { take } = side;
    return (
      <RibbonGutter
        ribbons={ribbons[position]}
        hunkCount={side.hunks.length}
        height={height}
        actions={
          take === null
            ? []
            : [
                {
                  side: position === 'left' ? 'old' : 'new',
                  symbol: position === 'left' ? '»' : '«',
                  label: take.label,
                  title: take.title,
                  disabledReason: (index) =>
                    readOnly ? 'The file is being saved.' : (take.disabledReason?.(index) ?? null),
                  onApply: (index) => {
                    if (resultEditor !== null) {
                      applyEdit(resultEditor, (text, lineBreak) => take.edit(index, text, lineBreak));
                    }
                  },
                },
              ]
        }
        testId={`merge-ribbons-${side.name}`}
      />
    );
  };

  return (
    <>
      <div className="flex border-b border-border bg-panel-2 text-small text-muted">
        <div className="min-w-0 flex-1 truncate px-pad" title={left.label}>
          {left.label}
        </div>
        <div style={{ width: gutterWidth }} />
        <div className="min-w-0 flex-1 truncate px-pad font-semibold text-text">{resultLabel}</div>
        <div style={{ width: gutterWidth }} />
        <div className="min-w-0 flex-1 truncate px-pad" title={right.label}>
          {right.label}
        </div>
      </div>
      <div className="flex min-h-0 flex-1">
        <div ref={leftRef} className="burl-readonly min-w-0 flex-1" data-testid={`merge-${left.name}`} />
        {gutter(left, 'left')}
        <div ref={resultRef} className="min-w-0 flex-1" data-testid="merge-result" />
        {gutter(right, 'right')}
        <div ref={rightRef} className="burl-readonly min-w-0 flex-1" data-testid={`merge-${right.name}`} />
      </div>
    </>
  );
}
