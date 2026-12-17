import { useEffect, useLayoutEffect, useRef } from 'react';
import type { Editor } from '../diff/useDiffEditor';
import { selectionLines, type LineRange } from './selectionLines';

/**
 * Reports the lines the editor's selection covers whenever it changes, and adds "Show History for Selection" to the
 * editor's context menu (the app's `Alt+H` also reaches the window from the editor).
 */
export function useLineSelection(
  editor: Editor | null,
  onChange: (range: LineRange) => void,
  onShowHistory: () => void,
): void {
  const latest = useRef({ onChange, onShowHistory });
  useLayoutEffect(() => {
    latest.current = { onChange, onShowHistory };
  });

  useEffect(() => {
    if (editor === null) {
      return undefined;
    }
    const selection = editor.onDidChangeCursorSelection((event) => {
      latest.current.onChange(selectionLines(event.selection));
    });
    const action = editor.addAction({
      id: 'burl.selectionHistory',
      label: 'Show History for Selection',
      contextMenuGroupId: 'history',
      run: () => {
        latest.current.onShowHistory();
      },
    });
    return () => {
      selection.dispose();
      action.dispose();
    };
  }, [editor]);
}
