import { useEffect } from 'react';
import { useColorScheme } from '../app/useColorScheme';
import { usePreferences } from '../app/usePreferences';
import { createDiffModel, forgetModel, monaco } from '../diff/monaco';
import { useDiffEditor } from '../diff/useDiffEditor';
import { monacoThemeName } from '../theme/monacoTheme';
import type { LineRange } from './selectionLines';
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
  const scheme = useColorScheme();
  const { preferences } = usePreferences();
  const [editor, ref] = useDiffEditor();
  const highlight = preferences?.syntaxHighlighting ?? true;
  const wordWrap = preferences?.wordWrap ?? false;
  useLineSelection(editor, onSelectLines, onShowSelectionHistory);

  useEffect(() => {
    monaco.editor.setTheme(monacoThemeName[scheme]);
  }, [scheme]);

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
