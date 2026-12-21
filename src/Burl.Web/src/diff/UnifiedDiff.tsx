import { useEffect, useMemo, useRef } from 'react';
import { useColorScheme } from '../app/useColorScheme';
import { monacoThemeName } from '../theme/monacoTheme';
import { applyCollapsedRegions } from './collapsedRegions';
import { highlightMode, unifiedDecorations } from './editorTools';
import { createDiffModel, forgetModel, monaco } from './monaco';
import type { DiffEditorsProps } from './SideBySideDiff';
import { selectedLineRange, selectionInUnified } from './lineSelection';
import { buildUnified, collapsibleContextRuns, splitLines } from './unified';
import { useDiffEditor } from './useDiffEditor';

/** One editor with the deleted lines inserted above the added ones; the gutter shows both line numbers (4.9). */
export function UnifiedDiff({
  path,
  oldText,
  newText,
  hunks,
  preferences,
  reveal,
  onSelectLines,
}: DiffEditorsProps) {
  const scheme = useColorScheme();
  const [editor, ref] = useDiffEditor();
  const model = useRef<monaco.editor.ITextModel | null>(null);
  const oldLines = useMemo(() => splitLines(oldText), [oldText]);
  const newLines = useMemo(() => splitLines(newText), [newText]);
  const document = useMemo(() => buildUnified(oldLines, newLines, hunks), [oldLines, newLines, hunks]);
  const runs = useMemo(
    () => collapsibleContextRuns(document.lines, preferences.contextLines),
    [document, preferences.contextLines],
  );
  const { syntaxHighlighting, highlight, wordWrap, collapseUnchanged } = preferences;
  const selectLines = useRef(onSelectLines);
  const latestLines = useRef(document.lines);
  useEffect(() => {
    selectLines.current = onSelectLines;
    latestLines.current = document.lines;
  });

  useEffect(() => {
    const subscription = editor?.onDidChangeCursorSelection((event) => {
      const lines = selectedLineRange(event.selection);
      selectLines.current?.(
        lines === null ? null : selectionInUnified(latestLines.current, lines[0], lines[1]),
      );
    });
    return () => {
      subscription?.dispose();
    };
  }, [editor]);

  useEffect(() => {
    monaco.editor.setTheme(monacoThemeName[scheme]);
  }, [scheme]);

  useEffect(() => {
    if (editor === null) {
      return;
    }
    const width = String(Math.max(oldLines.length, newLines.length)).length;
    const format = (value: number | null | undefined) => (value == null ? '' : String(value)).padStart(width);
    editor.updateOptions({
      wordWrap: wordWrap ? 'on' : 'off',
      lineNumbersMinChars: width * 2 + 2,
      lineNumbers: (line) => {
        const info = document.lines[line - 1];
        return `${format(info?.oldNumber)} ${format(info?.newNumber)}`;
      },
    });
  }, [editor, document, oldLines.length, newLines.length, wordWrap]);

  // The model of the current document. The effects below list the same inputs, so they run again after this one.
  useEffect(() => {
    if (editor === null) {
      return;
    }
    const created = createDiffModel(document.text, path, 'unified', syntaxHighlighting);
    editor.setModel(created);
    model.current = created;
    return () => {
      model.current = null;
      editor.setModel(null);
      forgetModel(created);
    };
  }, [editor, document, path, syntaxHighlighting]);

  useEffect(() => {
    if (editor === null || model.current === null) {
      return;
    }
    const decorations = editor.createDecorationsCollection(
      unifiedDecorations(document, hunks, oldLines, newLines, highlightMode(highlight)),
    );
    return () => {
      decorations.clear();
    };
  }, [editor, document, path, syntaxHighlighting, hunks, oldLines, newLines, highlight]);

  useEffect(() => {
    if (editor === null || model.current === null) {
      return;
    }
    const regions = runs.map((run) => ({
      foldStart: run.start > 1 ? run.start - 1 : run.start,
      foldEnd: run.start + run.length - 1,
    }));
    return applyCollapsedRegions([{ editor, model: model.current, regions }], collapseUnchanged);
  }, [editor, document, path, syntaxHighlighting, runs, collapseUnchanged]);

  useEffect(() => {
    const hunk = reveal === null ? undefined : document.hunks[reveal.index];
    if (editor === null || hunk === undefined) {
      return;
    }
    const line = Math.max(1, Math.min(hunk.start, editor.getModel()?.getLineCount() ?? 1));
    editor.revealLineInCenter(line);
    editor.setPosition({ lineNumber: line, column: 1 });
  }, [reveal, editor, document]);

  return <div ref={ref} className="min-h-0 min-w-0 flex-1" data-testid="unified-diff" />;
}
