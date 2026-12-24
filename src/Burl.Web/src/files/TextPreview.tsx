import { useEffect, useMemo } from 'react';
import { useMonacoTheme } from '../diff/useMonacoTheme';
import { usePreferences } from '../app/usePreferences';
import { gitLines } from '../diff/gitLines';
import { createDiffModel, forgetModel } from '../diff/monaco';
import { useDiffEditor } from '../diff/useDiffEditor';
import { gitRange, type LineRange } from './selectionLines';
import { useLineSelection } from './useLineSelection';

/** Read-only, syntax-highlighted text of a file. */
export function TextPreview({
  path,
  text,
  onSelectLines,
  onShowSelectionHistory,
}: {
  path: string;
  text: string;
  onSelectLines: (range: LineRange) => void;
  onShowSelectionHistory: () => void;
}) {
  useMonacoTheme();
  const { preferences } = usePreferences();
  const [editor, ref] = useDiffEditor();
  const highlight = preferences?.syntaxHighlighting ?? true;
  const wordWrap = preferences?.wordWrap ?? false;
  const numbers = useMemo(() => gitLines(text), [text]);
  useLineSelection(
    editor,
    (range) => {
      onSelectLines(gitRange(numbers, range));
    },
    onShowSelectionHistory,
  );

  useEffect(() => {
    editor?.updateOptions({ wordWrap: wordWrap ? 'on' : 'off' });
  }, [editor, wordWrap]);

  useEffect(() => {
    if (editor === null) {
      return undefined;
    }
    const model = createDiffModel(text, path, 'preview', highlight);
    editor.setModel(model);
    return () => {
      editor.setModel(null);
      forgetModel(model);
    };
  }, [editor, text, path, highlight]);

  return (
    <div ref={ref} data-testid="file-preview" aria-label={`Content of ${path}`} className="min-h-0 flex-1" />
  );
}
