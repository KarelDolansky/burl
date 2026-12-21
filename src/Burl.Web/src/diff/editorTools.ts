import type { IntralineHighlight } from '../api/settings';
import { pairLines, hunkKind, hunkRanges, type DiffSide, type Hunk } from './hunks';
import { intralineRanges, type HighlightMode } from './intraline';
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
    overviewRulerLanes: 1,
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

/** Whether the fold starting at `line` is collapsed: the hidden next line shares its top. */
export function isFolded(editor: Editor, line: number): boolean {
  return editor.getTopForLineNumber(line + 1) === editor.getTopForLineNumber(line);
}

const lineClass = { added: 'burl-line-added', deleted: 'burl-line-deleted', modified: 'burl-line-modified' };
const rulerColor = {
  added: { id: 'editorOverviewRuler.addedForeground' },
  deleted: { id: 'editorOverviewRuler.deletedForeground' },
  modified: { id: 'editorOverviewRuler.modifiedForeground' },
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
        ...(mode === 'none' ? {} : { className: lineClass[kind] }),
        overviewRuler: { color: rulerColor[rulerKind], position: monaco.editor.OverviewRulerLane.Full },
      },
    },
  ];
}

function inline(line: number, start: number, end: number, className: string): Decoration {
  return { range: new monaco.Range(line, start, line, end), options: { inlineClassName: className } };
}

/** Line and intra-line decorations of one side of the side-by-side view. */
export function sideDecorations(
  side: DiffSide,
  hunks: readonly Hunk[],
  oldLines: readonly string[],
  newLines: readonly string[],
  mode: HighlightMode,
): Decoration[] {
  const decorations: Decoration[] = [];
  for (const hunk of hunks) {
    const kind = hunkKind(hunk);
    const ranges = hunkRanges(hunk);
    if (side === 'old') {
      decorations.push(
        ...wholeLines(ranges.oldStart, ranges.oldEnd, mode, kind === 'deleted' ? 'deleted' : 'modified'),
      );
    } else {
      decorations.push(
        ...wholeLines(ranges.newStart, ranges.newEnd, mode, kind === 'added' ? 'added' : 'modified'),
      );
    }
    for (const pair of pairLines(hunk)) {
      const parts = intralineRanges(oldLines[pair.oldLine - 1] ?? '', newLines[pair.newLine - 1] ?? '', mode);
      const line = side === 'old' ? pair.oldLine : pair.newLine;
      for (const part of side === 'old' ? parts.old : parts.new) {
        decorations.push(inline(line, part.start, part.end, 'burl-inline-modified'));
      }
    }
  }
  return decorations;
}

/** Decorations of the unified view: deleted and added lines, and the changed parts of paired lines. */
export function unifiedDecorations(
  document: UnifiedDocument,
  hunks: readonly Hunk[],
  oldLines: readonly string[],
  newLines: readonly string[],
  mode: HighlightMode,
): Decoration[] {
  const decorations: Decoration[] = [];
  for (const unifiedHunk of document.hunks) {
    const hunk = hunks[unifiedHunk.index];
    if (hunk === undefined) {
      continue;
    }
    const deletedStart = unifiedHunk.start;
    const addedStart = deletedStart + hunk.oldCount;
    decorations.push(
      ...wholeLines(
        deletedStart,
        addedStart,
        mode,
        'deleted',
        hunkKind(hunk) === 'modified' ? 'modified' : 'deleted',
      ),
    );
    decorations.push(
      ...wholeLines(
        addedStart,
        addedStart + hunk.newCount,
        mode,
        'added',
        hunkKind(hunk) === 'modified' ? 'modified' : 'added',
      ),
    );
    pairLines(hunk).forEach((pair, index) => {
      const parts = intralineRanges(oldLines[pair.oldLine - 1] ?? '', newLines[pair.newLine - 1] ?? '', mode);
      for (const part of parts.old) {
        decorations.push(inline(deletedStart + index, part.start, part.end, 'burl-inline-deleted'));
      }
      for (const part of parts.new) {
        decorations.push(inline(addedStart + index, part.start, part.end, 'burl-inline-added'));
      }
    });
  }
  return decorations;
}
