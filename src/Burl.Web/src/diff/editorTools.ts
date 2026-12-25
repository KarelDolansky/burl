import type { IntralineHighlight } from '../api/settings';
import { hunkKind, hunkRanges, noConflicts, type ConflictHunks, type DiffSide, type Hunk } from './hunks';
import type { HighlightMode, PartsOfPair } from './intraline';
import { monaco } from './monaco';
import type { UnifiedDocument } from './unified';

type Editor = monaco.editor.ICodeEditor;
type Decoration = monaco.editor.IModelDeltaDecoration;

/** Line height of code at a font size: 19 px at the default 12.5 px. */
export function lineHeightFor(fontSize: number): number {
  return Math.round(fontSize * 1.52);
}

/** Font options of code editors from the preferences; an empty font means the built-in monospace fonts. */
export function codeFontOptions(
  codeFont: string,
  fontSize: number,
): Pick<monaco.editor.IEditorOptions, 'fontFamily' | 'fontSize' | 'lineHeight'> {
  const builtIn = getComputedStyle(document.documentElement).getPropertyValue('--font-code').trim();
  return {
    fontFamily: codeFont.trim() === '' ? builtIn : `${codeFont}, ${builtIn}`,
    fontSize,
    lineHeight: lineHeightFor(fontSize),
  };
}

/** The line height an editor uses now. */
export function lineHeightOf(editor: Editor): number {
  return editor.getOption(monaco.editor.EditorOption.lineHeight);
}

export function highlightMode(highlight: IntralineHighlight): HighlightMode {
  return highlight.toLowerCase() as HighlightMode;
}

/** Shared options of the diff viewer's editors (read-only until editing arrives); the font comes later. */
export function baseOptions(wordWrap: boolean): monaco.editor.IStandaloneEditorConstructionOptions {
  return {
    readOnly: true,
    domReadOnly: false,
    automaticLayout: true,
    minimap: { enabled: false },
    scrollBeyondLastLine: false,
    folding: true,
    showFoldingControls: 'never',
    foldingHighlight: false,
    glyphMargin: false,
    renderLineHighlight: 'line',
    overviewRulerLanes: 3,
    hideCursorInOverviewRuler: true,
    overviewRulerBorder: false,
    stickyScroll: { enabled: false },
    wordWrap: wordWrap ? 'on' : 'off',
    scrollbar: { verticalScrollbarSize: 12, horizontalScrollbarSize: 12, alwaysConsumeMouseWheel: true },
    padding: { top: 0, bottom: 0 },
  };
}

/** Top of `line` in content pixels including view zones; `lineCount + 1` is the bottom of the last line. */
export function topOfLine(editor: Editor, line: number): number {
  const count = editor.getModel()?.getLineCount() ?? 1;
  if (line > count) {
    return editor.getTopForLineNumber(count, true) + lineHeightOf(editor);
  }
  return editor.getTopForLineNumber(Math.max(1, line), true);
}

/** Continuous line position (line `n` spans `[n, n + 1)`) at the top edge of the viewport. */
export function positionAtScrollTop(editor: Editor): number {
  const scrollTop = editor.getScrollTop();
  const count = editor.getModel()?.getLineCount() ?? 1;
  let low = 1;
  let high = count;
  while (low < high) {
    const middle = (low + high + 1) >> 1;
    if (topOfLine(editor, middle) <= scrollTop) {
      low = middle;
    } else {
      high = middle - 1;
    }
  }
  const top = topOfLine(editor, low);
  const height = topOfLine(editor, low + 1) - top;
  return low + (height > 0 ? Math.min(1, (scrollTop - top) / height) : 0);
}

/** The scroll top that puts a continuous line position at the top edge of the viewport. */
export function scrollTopForPosition(editor: Editor, position: number): number {
  const line = Math.floor(position);
  const top = topOfLine(editor, line);
  return top + (position - line) * (topOfLine(editor, line + 1) - top);
}

export function trySetScrollTop(editor: Editor, scrollTop: number): boolean {
  const previous = editor.getScrollTop();
  editor.setScrollTop(scrollTop);
  return editor.getScrollTop() !== previous;
}

/** Whether the fold starting at `line` is collapsed: the hidden next line shares its top. */
export function isFolded(editor: Editor, line: number): boolean {
  return editor.getTopForLineNumber(line + 1) === editor.getTopForLineNumber(line);
}

const lineClass = {
  added: 'burl-line-added',
  deleted: 'burl-line-deleted',
  modified: 'burl-line-modified',
  conflict: 'burl-line-conflict',
};
const markClass = {
  added: 'burl-mark-added',
  deleted: 'burl-mark-deleted',
  modified: 'burl-mark-modified',
  conflict: 'burl-mark-conflict',
};
const rulerColor = {
  added: { id: 'editorOverviewRuler.addedForeground' },
  deleted: { id: 'editorOverviewRuler.deletedForeground' },
  modified: { id: 'editorOverviewRuler.modifiedForeground' },
  conflict: { id: 'editorOverviewRuler.deletedForeground' },
};

function wholeLines(
  start: number,
  end: number,
  mode: HighlightMode,
  kind: keyof typeof lineClass,
  rulerKind: keyof typeof rulerColor = kind,
): Decoration[] {
  if (end <= start) {
    return [];
  }
  return [
    {
      range: new monaco.Range(start, 1, end - 1, 1),
      options: {
        isWholeLine: true,
        linesDecorationsClassName: `burl-mark ${markClass[kind]}`,
        ...(mode === 'none' ? {} : { className: lineClass[kind] }),
        overviewRuler: { color: rulerColor[rulerKind], position: monaco.editor.OverviewRulerLane.Right },
      },
    },
  ];
}

/** The decorations of a diff in one editor. */
export interface ChangeDecorations {
  /** The changed lines. */
  lines: Decoration[];
  /** The changed parts of the lines from `first` to `last`. */
  partsWithin: (first: number, last: number) => Decoration[];
}

/** Lines of an editor that are paired with the lines of the other side: the n-th one is in the n-th pair of a hunk. */
interface PairedLines {
  start: number;
  count: number;
  hunk: Hunk;
  side: DiffSide;
  className: string;
}

function pairedLines(start: number, hunk: Hunk, side: DiffSide, className: string): PairedLines[] {
  const count = Math.min(hunk.oldCount, hunk.newCount);
  return count === 0 ? [] : [{ start, count, hunk, side, className }];
}

/** Finds the changed parts in `blocks`, which are in the order of their lines. */
function partsWithin(blocks: readonly PairedLines[], partsOf: PartsOfPair): ChangeDecorations['partsWithin'] {
  return (first, last) => {
    let low = 0;
    let high = blocks.length;
    while (low < high) {
      const middle = (low + high) >> 1;
      const block = blocks[middle];
      if (block !== undefined && block.start + block.count <= first) {
        low = middle + 1;
      } else {
        high = middle;
      }
    }
    const decorations: Decoration[] = [];
    for (let index = low; index < blocks.length; index += 1) {
      const block = blocks[index];
      if (block === undefined || block.start > last) {
        break;
      }
      const { start, count, hunk, side, className } = block;
      const end = Math.min(start + count - 1, last);
      for (let line = Math.max(start, first); line <= end; line += 1) {
        const pair = line - start;
        for (const part of partsOf(hunk.oldStart + pair, hunk.newStart + pair)[side]) {
          decorations.push({
            range: new monaco.Range(line, part.start, line, part.end),
            options: { inlineClassName: className },
          });
        }
      }
    }
    return decorations;
  };
}

/** Line and intra-line decorations of one side of the side-by-side view. */
export function sideDecorations(
  side: DiffSide,
  hunks: readonly Hunk[],
  partsOf: PartsOfPair,
  mode: HighlightMode,
  conflicts: ConflictHunks = noConflicts,
): ChangeDecorations {
  const lines: Decoration[] = [];
  const paired: PairedLines[] = [];
  for (const [index, hunk] of hunks.entries()) {
    const kind = hunkKind(hunk);
    const ranges = hunkRanges(hunk);
    const start = side === 'old' ? ranges.oldStart : ranges.newStart;
    const end = side === 'old' ? ranges.oldEnd : ranges.newEnd;
    if (conflicts.has(index)) {
      lines.push(...wholeLines(start, end, mode, 'conflict'));
      continue;
    }
    lines.push(...wholeLines(start, end, mode, kind));
    paired.push(...pairedLines(start, hunk, side, 'burl-inline-modified'));
  }
  return { lines, partsWithin: partsWithin(paired, partsOf) };
}

/** Decorations of the unified view: deleted and added lines, and the changed parts of paired lines. */
export function unifiedDecorations(
  document: UnifiedDocument,
  hunks: readonly Hunk[],
  partsOf: PartsOfPair,
  mode: HighlightMode,
): ChangeDecorations {
  const lines: Decoration[] = [];
  const paired: PairedLines[] = [];
  for (const unifiedHunk of document.hunks) {
    const hunk = hunks[unifiedHunk.index];
    if (hunk === undefined) {
      continue;
    }
    const isModified = hunkKind(hunk) === 'modified';
    const deletedStart = unifiedHunk.start;
    const addedStart = deletedStart + hunk.oldCount;
    lines.push(
      ...wholeLines(deletedStart, addedStart, mode, 'deleted', isModified ? 'modified' : 'deleted'),
      ...wholeLines(addedStart, addedStart + hunk.newCount, mode, 'added', isModified ? 'modified' : 'added'),
    );
    paired.push(
      ...pairedLines(deletedStart, hunk, 'old', 'burl-inline-deleted'),
      ...pairedLines(addedStart, hunk, 'new', 'burl-inline-added'),
    );
  }
  return { lines, partsWithin: partsWithin(paired, partsOf) };
}
