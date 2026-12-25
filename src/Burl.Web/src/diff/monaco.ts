import * as monaco from 'monaco-editor/editor';
import 'monaco-editor/features/bracketMatching/register';
import 'monaco-editor/features/clipboard/register';
import 'monaco-editor/features/codicon/register';
import 'monaco-editor/features/contextmenu/register';
import 'monaco-editor/features/cursorUndo/register';
import 'monaco-editor/features/find/register';
import 'monaco-editor/features/folding/register';
import 'monaco-editor/features/gotoLine/register';
import 'monaco-editor/features/indentation/register';
import 'monaco-editor/features/lineSelection/register';
import 'monaco-editor/features/linesOperations/register';
import 'monaco-editor/features/longLinesHelper/register';
import 'monaco-editor/features/middleScroll/register';
import 'monaco-editor/features/multicursor/register';
import 'monaco-editor/features/readOnlyMessage/register';
import 'monaco-editor/features/smartSelect/register';
import 'monaco-editor/features/unicodeHighlighter/register';
import 'monaco-editor/features/wordHighlighter/register';
import 'monaco-editor/features/wordOperations/register';
import 'monaco-editor/features/wordPartOperations/register';
import 'monaco-editor/languages/definitions/register.all';
import EditorWorker from 'monaco-editor/editor/editor.worker?worker';
import { languageForPath } from './languages';

/**
 * Monaco with every editor feature and the Monarch tokenizers of all languages, but no language services: a diff
 * viewer needs highlighting, not IntelliSense, so only the editor worker exists.
 */
self.MonacoEnvironment = {
  getWorker: () => new EditorWorker(),
};

/** URI scheme of the diff viewer's models; the collapse provider below serves only these. */
export const diffScheme = 'burl-diff';

/** Decorations of each diff model that keep its foldable ranges at their lines while the text is edited. */
const collapsibleRanges = new Map<string, string[]>();
const collapsibleRangesChanged = new monaco.Emitter<monaco.languages.FoldingRangeProvider>();

const collapseProvider: monaco.languages.FoldingRangeProvider = {
  onDidChange: collapsibleRangesChanged.event,
  provideFoldingRanges: (model) =>
    (collapsibleRanges.get(model.uri.toString()) ?? []).flatMap((_, index) => {
      const range = collapsibleRange(model, index);
      return range === null || range.start >= range.end ? [] : [range];
    }),
};
monaco.languages.registerFoldingRangeProvider({ scheme: diffScheme }, collapseProvider);

// F7 goes through the changes of a file, not through the occurrences of the word at the cursor.
monaco.editor.addKeybindingRules([
  { keybinding: monaco.KeyCode.F7, command: '-editor.action.wordHighlight.next' },
  { keybinding: monaco.KeyMod.Shift | monaco.KeyCode.F7, command: '-editor.action.wordHighlight.prev' },
]);

/**
 * Sets the foldable ranges of a diff model: the unchanged regions. Set them before the model is attached to an
 * editor, so the editor's first folding computation includes them.
 */
export function setCollapsibleRanges(
  model: monaco.editor.ITextModel,
  ranges: monaco.languages.FoldingRange[],
): void {
  const key = model.uri.toString();
  // From the end of the visible line, as Monaco tracks its folds: a line added there becomes part of the range.
  const decorations = ranges.map(({ start, end }) => ({
    range: new monaco.Range(start, model.getLineMaxColumn(start), end, model.getLineMaxColumn(end)),
    options: {},
  }));
  collapsibleRanges.set(key, model.deltaDecorations(collapsibleRanges.get(key) ?? [], decorations));
  refreshCollapsibleRanges();
}

/** Makes the editors compute their folding ranges again. */
export function refreshCollapsibleRanges(): void {
  collapsibleRangesChanged.fire(collapseProvider);
}

/** Where the foldable range with this index is now, after the edits made since it was set. */
export function collapsibleRange(
  model: monaco.editor.ITextModel,
  index: number,
): monaco.languages.FoldingRange | null {
  const id = collapsibleRanges.get(model.uri.toString())?.[index];
  const range = id === undefined ? null : model.getDecorationRange(id);
  return range === null ? null : { start: range.startLineNumber, end: range.endLineNumber };
}

export function forgetModel(model: monaco.editor.ITextModel): void {
  collapsibleRanges.delete(model.uri.toString());
  model.dispose();
}

let modelCounter = 0;

/** Length from which brackets are not coloured by pairs: Monaco parses the whole text for it before the first frame. */
const maxBracketPairsLength = 500_000;

/** A model for one side of a diff, highlighted by the language of `path` unless highlighting is off. */
export function createDiffModel(
  text: string,
  path: string,
  side: string,
  highlight: boolean,
): monaco.editor.ITextModel {
  modelCounter += 1;
  const language = highlight ? languageForPath(path, monaco.languages.getLanguages()) : 'plaintext';
  const uri = monaco.Uri.from({ scheme: diffScheme, path: `/${String(modelCounter)}/${side}/${path}` });
  const model = monaco.editor.createModel(text, language, uri);
  if (text.length > maxBracketPairsLength) {
    model.updateOptions({
      bracketColorizationOptions: { enabled: false, independentColorPoolPerBracketType: false },
    });
  }
  return model;
}

export { monaco };
