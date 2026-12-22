import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { useEffect, useMemo, useRef, useState } from 'react';
import { queryKeys } from '../api/queryKeys';
import { fetchTextHunks, type Hunk } from '../api/repositories';
import type { Preferences } from '../api/settings';
import { useThemeName } from '../app/useThemeName';
import {
  highlightMode,
  positionAtScrollTop,
  scrollTopForPosition,
  sideDecorations,
} from '../diff/editorTools';
import { hunkRanges, mapLine, type DiffSide, type HunkRanges } from '../diff/hunks';
import { hunkParts } from '../diff/intraline';
import { createDiffModel, forgetModel, monaco } from '../diff/monaco';
import { revertHunk } from '../diff/revert';
import { RibbonGutter } from '../diff/RibbonGutter';
import { measureRibbons, type Ribbon } from '../diff/ribbons';
import { splitLines } from '../diff/unified';
import { useDiffEditor, type Editor } from '../diff/useDiffEditor';
import { useCommand } from '../keyboard/useCommand';
import { monacoThemeName } from '../theme/monacoTheme';
import { useDebouncedValue } from '../ui/useDebouncedValue';
import { sameContent } from './editBuffers';

const hunksDelay = 300;
const noHunks: Hunk[] = [];
const buttonClass =
  'rounded-ui border border-border bg-bg px-2 text-small hover:bg-hover disabled:opacity-50';

/** Lines of `to` that differ from `from`, swapped so that `to` is the old side of the hunk. */
function swapSides(hunk: Hunk): Hunk {
  return {
    oldStart: hunk.newStart,
    oldCount: hunk.newCount,
    newStart: hunk.oldStart,
    newCount: hunk.oldCount,
  };
}

/** Hunks between two texts from git, for one gutter of the merge view; `current` once they match `version`. */
function useMergeHunks(
  repoId: string,
  path: string,
  pane: 'disk' | 'mine',
  identity: string,
  texts: () => { oldContent: string; newContent: string },
  whitespace: Preferences['whitespace'],
  version: number,
) {
  const settled = useDebouncedValue(version, hunksDelay);
  const query = useQuery({
    queryKey: queryKeys.mergeHunks(repoId, path, pane, identity, whitespace, settled),
    queryFn: () => fetchTextHunks(repoId, { ...texts(), whitespace }),
    placeholderData: keepPreviousData,
  });
  return {
    hunks: query.data?.hunks ?? noHunks,
    current: settled === version && query.data !== undefined && !query.isPlaceholderData,
    error: query.error,
  };
}

/**
 * Merges an unsaved edit with a newer version of the file on disk (4.9 Conflicts): the version on disk on the left,
 * the result in the middle, the edit as it was when the merge started on the right. The result starts as the edit;
 * the arrows copy a hunk from either side into it, and it can be edited directly. Saving writes the result over the
 * version on disk shown on the left; until then the edit stays as it was.
 */
export function MergeView({
  repoId,
  path,
  disk,
  mine,
  result,
  version,
  preferences,
  saving,
  onResultChange,
  onSave,
  onCancel,
}: {
  repoId: string;
  path: string;
  disk: { text: string; hash: string };
  mine: { text: string; id: number };
  result: string;
  /** Counts edits of the result. */
  version: number;
  preferences: Preferences;
  saving: boolean;
  onResultChange: (text: string) => void;
  onSave: () => void;
  onCancel: () => void;
}) {
  const theme = useThemeName();
  const [diskEditor, diskRef] = useDiffEditor();
  const [resultEditor, resultRef] = useDiffEditor();
  const [mineEditor, mineRef] = useDiffEditor();
  const latest = useRef({ result, onResultChange, onSave });
  useEffect(() => {
    latest.current = { result, onResultChange, onSave };
  });

  const { whitespace, syntaxHighlighting, highlight } = preferences;
  const left = useMergeHunks(
    repoId,
    path,
    'disk',
    disk.hash,
    () => ({ oldContent: disk.text, newContent: latest.current.result }),
    whitespace,
    version,
  );
  const right = useMergeHunks(
    repoId,
    path,
    'mine',
    String(mine.id),
    () => ({ oldContent: latest.current.result, newContent: mine.text }),
    whitespace,
    version,
  );
  const leftRanges = useMemo(() => left.hunks.map(hunkRanges), [left.hunks]);
  const rightRanges = useMemo(() => right.hunks.map(hunkRanges), [right.hunks]);
  const [ribbons, setRibbons] = useState<{ left: Ribbon[]; right: Ribbon[] }>({ left: [], right: [] });
  const models = useRef<{
    disk: monaco.editor.ITextModel;
    result: monaco.editor.ITextModel;
    mine: monaco.editor.ITextModel;
  } | null>(null);

  useEffect(() => {
    for (const editor of [diskEditor, mineEditor]) {
      editor?.updateOptions({ readOnly: true });
    }
  }, [diskEditor, mineEditor]);

  useEffect(() => {
    resultEditor?.updateOptions({ readOnly: saving });
  }, [resultEditor, saving]);

  useEffect(() => {
    monaco.editor.setTheme(monacoThemeName[theme]);
  }, [theme]);

  const externalResult = useRef<(() => void) | null>(null);

  // The result's model lives as long as the view: its undo history holds the merge.
  useEffect(() => {
    if (diskEditor === null || resultEditor === null || mineEditor === null) {
      return;
    }
    const created = {
      disk: createDiffModel('', path, 'merge-disk', syntaxHighlighting),
      result: createDiffModel(latest.current.result, path, 'merge-result', syntaxHighlighting),
      mine: createDiffModel('', path, 'merge-mine', syntaxHighlighting),
    };
    diskEditor.setModel(created.disk);
    resultEditor.setModel(created.result);
    mineEditor.setModel(created.mine);
    models.current = created;
    let applying = false;
    let emitted = latest.current.result;
    const subscription = created.result.onDidChangeContent(() => {
      if (!applying) {
        emitted = created.result.getValue();
        latest.current.onResultChange(emitted);
      }
    });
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
      subscription.dispose();
      models.current = null;
      diskEditor.setModel(null);
      resultEditor.setModel(null);
      mineEditor.setModel(null);
      forgetModel(created.disk);
      forgetModel(created.result);
      forgetModel(created.mine);
    };
  }, [diskEditor, resultEditor, mineEditor, path, syntaxHighlighting]);

  useEffect(() => {
    externalResult.current?.();
  }, [result]);

  useCommand('file.save', () => {
    latest.current.onSave();
  });

  useEffect(() => {
    const model = models.current?.disk;
    if (model !== undefined && !sameContent(model.getValue(), disk.text)) {
      model.setValue(disk.text);
    }
  }, [disk.text, diskEditor, resultEditor, mineEditor, path, syntaxHighlighting]);

  useEffect(() => {
    const model = models.current?.mine;
    if (model !== undefined && !sameContent(model.getValue(), mine.text)) {
      model.setValue(mine.text);
    }
  }, [mine.text, diskEditor, resultEditor, mineEditor, path, syntaxHighlighting]);

  // Disk and edit show what differs from the result; the result shows what differs from disk.
  useEffect(() => {
    if (diskEditor === null || resultEditor === null || mineEditor === null || models.current === null) {
      return;
    }
    const mode = highlightMode(highlight);
    const diskLines = splitLines(disk.text);
    const resultLines = splitLines(result);
    const mineLines = splitLines(mine.text);
    const leftParts = hunkParts(left.hunks, diskLines, resultLines, mode);
    const rightParts = hunkParts(right.hunks, resultLines, mineLines, mode);
    const collections = [
      diskEditor.createDecorationsCollection(sideDecorations('old', left.hunks, leftParts, mode)),
      resultEditor.createDecorationsCollection(sideDecorations('new', left.hunks, leftParts, mode)),
      mineEditor.createDecorationsCollection(sideDecorations('new', right.hunks, rightParts, mode)),
    ];
    return () => {
      collections.forEach((collection) => {
        collection.clear();
      });
    };
  }, [
    diskEditor,
    resultEditor,
    mineEditor,
    disk.text,
    result,
    mine.text,
    left.hunks,
    right.hunks,
    highlight,
    path,
    syntaxHighlighting,
  ]);

  // The result leads the scroll position; both sides follow it through their hunks.
  useEffect(() => {
    if (diskEditor === null || resultEditor === null || mineEditor === null) {
      return;
    }
    const ignored = new Set<Editor>();
    let scheduled = 0;
    const redraw = () => {
      if (scheduled === 0) {
        scheduled = requestAnimationFrame(() => {
          scheduled = 0;
          setRibbons({
            left: measureRibbons(diskEditor, resultEditor, left.hunks, leftRanges),
            right: measureRibbons(resultEditor, mineEditor, right.hunks, rightRanges),
          });
        });
      }
    };
    const scrollTo = (editor: Editor, position: number) => {
      const top = scrollTopForPosition(editor, position);
      if (Math.abs(editor.getScrollTop() - top) >= 0.5) {
        ignored.add(editor);
        editor.setScrollTop(top);
      }
    };
    const resultPosition = (source: Editor): number => {
      const position = positionAtScrollTop(source);
      if (source === diskEditor) {
        return mapLine(leftRanges, position, 'old');
      }
      return source === mineEditor ? mapLine(rightRanges, position, 'new') : position;
    };
    const follow = (source: Editor) => (event: monaco.IScrollEvent) => {
      redraw();
      if (!event.scrollTopChanged || !preferences.syncScroll) {
        return;
      }
      if (ignored.delete(source)) {
        return;
      }
      const position = resultPosition(source);
      const sides: [Editor, readonly HunkRanges[], DiffSide][] = [
        [diskEditor, leftRanges, 'new'],
        [mineEditor, rightRanges, 'old'],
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
    const subscriptions = [diskEditor, resultEditor, mineEditor].flatMap((editor) => [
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
    diskEditor,
    resultEditor,
    mineEditor,
    left.hunks,
    right.hunks,
    leftRanges,
    rightRanges,
    preferences.syncScroll,
  ]);

  // A hunk from either side replaces its lines in the result, as one edit that Ctrl+Z undoes.
  const take = (hunk: Hunk | undefined, from: 'disk' | 'mine') => {
    const model = models.current?.result;
    if (hunk === undefined || model === undefined || resultEditor === null) {
      return;
    }
    const replacement =
      from === 'disk'
        ? revertHunk(hunk, disk.text, model.getValue(), model.getEOL())
        : revertHunk(swapSides(hunk), mine.text, model.getValue(), model.getEOL());
    const start = model.getPositionAt(replacement.start);
    const end = model.getPositionAt(replacement.end);
    resultEditor.pushUndoStop();
    resultEditor.executeEdits('burl-merge', [
      {
        range: new monaco.Range(start.lineNumber, start.column, end.lineNumber, end.column),
        text: replacement.text,
        forceMoveMarkers: true,
      },
    ]);
    resultEditor.pushUndoStop();
    resultEditor.setPosition(start);
    resultEditor.focus();
  };
  const height = resultEditor?.getLayoutInfo().height ?? 0;
  const error = left.error ?? right.error;

  return (
    <div className="flex min-h-0 flex-1 flex-col" role="region" aria-label={`Merge ${path}`}>
      <div className="flex items-center gap-2 border-b border-border px-pad py-1 text-small">
        <span className="min-w-0 flex-1 truncate">
          <span className="font-semibold">{path}</span>: take changes from the file on disk (») or from your
          edit («) into the result, or edit it. Saving replaces the file on disk.
        </span>
        <button type="button" className={buttonClass} onClick={onCancel}>
          Cancel
        </button>
        <button
          type="button"
          className="rounded-ui bg-accent px-2 text-small text-accent-text disabled:opacity-50"
          disabled={saving}
          onClick={onSave}
        >
          Save result
        </button>
      </div>
      {error !== null && (
        <div role="alert" className="border-b border-border bg-del-bg px-pad py-1 text-small">
          {error.message}
        </div>
      )}
      <div className="flex border-b border-border bg-panel-2 text-small text-muted">
        <div className="min-w-0 flex-1 px-pad">On disk</div>
        <div style={{ width: 56 }} />
        <div className="min-w-0 flex-1 px-pad font-semibold text-text">Result</div>
        <div style={{ width: 56 }} />
        <div className="min-w-0 flex-1 px-pad">Your edit</div>
      </div>
      <div className="flex min-h-0 flex-1">
        <div ref={diskRef} className="burl-readonly min-w-0 flex-1" data-testid="merge-disk" />
        <RibbonGutter
          ribbons={ribbons.left}
          hunkCount={left.hunks.length}
          height={height}
          actions={
            left.current
              ? [
                  {
                    side: 'old',
                    symbol: '»',
                    label: (index) => `Take change ${String(index + 1)} from disk`,
                    title: 'Take this change from the file on disk (Ctrl+Z undoes it)',
                    disabledReason: null,
                    onApply: (index) => {
                      take(left.hunks[index], 'disk');
                    },
                  },
                ]
              : []
          }
          testId="merge-ribbons-disk"
        />
        <div ref={resultRef} className="min-w-0 flex-1" data-testid="merge-result" />
        <RibbonGutter
          ribbons={ribbons.right}
          hunkCount={right.hunks.length}
          height={height}
          actions={
            right.current
              ? [
                  {
                    side: 'new',
                    symbol: '«',
                    label: (index) => `Take change ${String(index + 1)} from your edit`,
                    title: 'Take this change from your edit (Ctrl+Z undoes it)',
                    disabledReason: null,
                    onApply: (index) => {
                      take(right.hunks[index], 'mine');
                    },
                  },
                ]
              : []
          }
          testId="merge-ribbons-mine"
        />
        <div ref={mineRef} className="burl-readonly min-w-0 flex-1" data-testid="merge-mine" />
      </div>
    </div>
  );
}
