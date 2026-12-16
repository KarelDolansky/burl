import { useCallback, useState } from 'react';
import { baseOptions } from './editorTools';
import { monaco } from './monaco';

export type Editor = monaco.editor.IStandaloneCodeEditor;

/**
 * Creates a Monaco editor in the element the returned callback ref receives, and disposes it when the element goes
 * away. F7 and Shift+F7 run `onNavigate` while the editor has focus.
 */
export function useDiffEditor(onNavigate: {
  current: (direction: 1 | -1) => void;
}): [Editor | null, (element: HTMLDivElement | null) => (() => void) | undefined] {
  const [editor, setEditor] = useState<Editor | null>(null);
  const ref = useCallback(
    (element: HTMLDivElement | null) => {
      if (element === null) {
        return undefined;
      }
      const created = monaco.editor.create(element, { ...baseOptions(false), model: null });
      const actions = [
        created.addAction({
          id: 'burl.nextChange',
          label: 'Next change',
          keybindings: [monaco.KeyCode.F7],
          run: () => {
            onNavigate.current(1);
          },
        }),
        created.addAction({
          id: 'burl.previousChange',
          label: 'Previous change',
          keybindings: [monaco.KeyMod.Shift | monaco.KeyCode.F7],
          run: () => {
            onNavigate.current(-1);
          },
        }),
      ];
      setEditor(created);
      return () => {
        actions.forEach((action) => {
          action.dispose();
        });
        created.dispose();
        setEditor(null);
      };
    },
    [onNavigate],
  );
  return [editor, ref];
}
