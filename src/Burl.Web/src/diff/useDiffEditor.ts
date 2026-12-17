import { useCallback, useState } from 'react';
import { baseOptions } from './editorTools';
import { monaco } from './monaco';

export type Editor = monaco.editor.IStandaloneCodeEditor;

/**
 * Creates a Monaco editor in the element the returned callback ref receives, and disposes it when the element goes
 * away. Keys the editor does not handle reach the window, so the app's shortcuts also work in it.
 */
export function useDiffEditor(): [
  Editor | null,
  (element: HTMLDivElement | null) => (() => void) | undefined,
] {
  const [editor, setEditor] = useState<Editor | null>(null);
  const ref = useCallback((element: HTMLDivElement | null) => {
    if (element === null) {
      return undefined;
    }
    const created = monaco.editor.create(element, { ...baseOptions(false), model: null });
    setEditor(created);
    return () => {
      created.dispose();
      setEditor(null);
    };
  }, []);
  return [editor, ref];
}
