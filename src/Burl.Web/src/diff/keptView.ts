import type { monaco } from './monaco';

/** The cursor and the scroll position of an editor, kept for the next model of the same file. */
export interface KeptView {
  fileKey: string;
  state: monaco.editor.ICodeEditorViewState | null;
}

export function keepView(editor: monaco.editor.ICodeEditor, fileKey: string): KeptView {
  return { fileKey, state: editor.saveViewState() };
}

/** Restores the view when the editor's new model is a newer version of the same file. Folding has its own rules. */
export function restoreView(editor: monaco.editor.ICodeEditor, fileKey: string, kept: KeptView | null): void {
  if (kept?.fileKey === fileKey && kept.state !== null) {
    editor.restoreViewState({ ...kept.state, contributionsState: {} });
  }
}
