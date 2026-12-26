import { useEffect, useRef, type RefObject } from 'react';
import type { ChangeDecorations } from './editorTools';
import { monaco } from './monaco';

/** Lines around the visible ones whose changed parts are found too, so a short scroll finds them ready. */
const surroundingLines = 50;

/** The changes of a diff as one editor shows them. */
export interface ChangeHighlight {
  /** Replaces the shown changes; they describe the text the editor has now. */
  show: (changes: ChangeDecorations) => void;
  dispose: () => void;
}

interface Shown {
  changes: ChangeDecorations;
  model: monaco.editor.ITextModel;
  version: number;
  /** The lines whose changed parts are decorated. */
  first: number;
  last: number;
}

const noLines = { first: 0, last: -1 };

/**
 * Decorates the changed lines at once, and the changed parts of lines only near the visible ones: finding them all
 * takes seconds for a file with many thousands of changed lines. Edits move the decorations along with the text; parts
 * of other lines wait until changes of the edited text are shown.
 */
export function createChangeHighlight(editor: monaco.editor.ICodeEditor): ChangeHighlight {
  const lines = editor.createDecorationsCollection();
  const parts = editor.createDecorationsCollection();
  let shown: Shown | null = null;

  const showParts = () => {
    if (shown === null || editor.getModel() !== shown.model || shown.model.getVersionId() !== shown.version) {
      return;
    }
    const visible = editor.getVisibleRanges();
    const top = visible[0]?.startLineNumber;
    const bottom = visible.at(-1)?.endLineNumber;
    if (top === undefined || bottom === undefined || (top >= shown.first && bottom <= shown.last)) {
      return;
    }
    shown.first = top - surroundingLines;
    shown.last = bottom + surroundingLines;
    const { partsWithin } = shown.changes;
    parts.set(
      visible.flatMap((range, index) =>
        partsWithin(
          range.startLineNumber - (index === 0 ? surroundingLines : 0),
          range.endLineNumber + (index === visible.length - 1 ? surroundingLines : 0),
        ),
      ),
    );
  };

  const subscriptions = [
    editor.onDidScrollChange(showParts),
    editor.onDidLayoutChange(showParts),
    editor.onDidChangeHiddenAreas(() => {
      if (shown !== null) {
        shown = { ...shown, ...noLines };
      }
      showParts();
    }),
  ];

  return {
    show: (changes) => {
      const model = editor.getModel();
      if (model === null) {
        return;
      }
      lines.set(changes.lines);
      shown = { changes, model, version: model.getVersionId(), ...noLines };
      showParts();
    },
    dispose: () => {
      subscriptions.forEach((subscription) => {
        subscription.dispose();
      });
      lines.clear();
      parts.clear();
    },
  };
}

/** The highlight of an editor, for effects that run after the editor has its model. */
export function useChangeHighlight(
  editor: monaco.editor.ICodeEditor | null,
): RefObject<ChangeHighlight | null> {
  const highlight = useRef<ChangeHighlight | null>(null);
  useEffect(() => {
    if (editor === null) {
      return;
    }
    const created = createChangeHighlight(editor);
    highlight.current = created;
    return () => {
      highlight.current = null;
      created.dispose();
    };
  }, [editor]);
  return highlight;
}
