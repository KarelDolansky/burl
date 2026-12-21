import { useCallback, useEffect, useState } from 'react';
import { usePreferences } from '../app/usePreferences';
import { baseOptions, codeFontOptions } from './editorTools';
import { monaco } from './monaco';

export type Editor = monaco.editor.IStandaloneCodeEditor;

/** Default code font size until the preferences have loaded. */
const defaultFontSize = 12.5;

/**
 * Creates a Monaco editor in the element the returned callback ref receives, and disposes it when the element goes
 * away. It uses the code font of the preferences and follows changes to it. Keys the editor does not handle reach the
 * window, so the app's shortcuts also work in it.
 */
export function useDiffEditor(): [
  Editor | null,
  (element: HTMLDivElement | null) => (() => void) | undefined,
] {
  const [editor, setEditor] = useState<Editor | null>(null);
  const { preferences } = usePreferences();
  const codeFont = preferences?.codeFont ?? '';
  const fontSize = preferences?.codeFontSize ?? defaultFontSize;
  useEffect(() => {
    editor?.updateOptions(codeFontOptions(codeFont, fontSize));
  }, [editor, codeFont, fontSize]);
  const ref = useCallback((element: HTMLDivElement | null) => {
    if (element === null) {
      return undefined;
    }
    const created = monaco.editor.create(element, {
      ...baseOptions(false),
      ...codeFontOptions('', defaultFontSize),
      model: null,
    });
    setEditor(created);
    return () => {
      created.dispose();
      setEditor(null);
    };
  }, []);
  return [editor, ref];
}
