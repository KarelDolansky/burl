import type { DiffSide, Hunk } from './hunks';
import type { UnifiedLine } from './unified';

/** Changed lines picked in a diff: removed lines numbered on the old side, added lines on the new side. */
export interface LineSelection {
  removed: number[];
  added: number[];
}

function range(start: number, count: number): number[] {
  return Array.from({ length: count }, (_, offset) => start + offset);
}

/** Every changed line of a hunk. */
export function wholeHunk(hunk: Hunk): LineSelection {
  return { removed: range(hunk.oldStart, hunk.oldCount), added: range(hunk.newStart, hunk.newCount) };
}

/** The symbol of the button that stages (+) or unstages (−) a change. */
export function stagingSymbol(verb: 'Stage' | 'Unstage'): string {
  return verb === 'Stage' ? '+' : '−';
}

export function isEmptySelection(selection: LineSelection): boolean {
  return selection.removed.length === 0 && selection.added.length === 0;
}

/**
 * The changes within lines `first`…`last` of one side of a side-by-side diff. A hunk whose lines on that side are all
 * selected counts whole, so selecting a replaced block also takes the lines it replaced; a partly selected hunk gives
 * only the selected lines of that side.
 */
export function selectionOnSide(
  hunks: readonly Hunk[],
  side: DiffSide,
  first: number,
  last: number,
): LineSelection {
  const selection: LineSelection = { removed: [], added: [] };
  for (const hunk of hunks) {
    const [start, count] = side === 'old' ? [hunk.oldStart, hunk.oldCount] : [hunk.newStart, hunk.newCount];
    const lines = range(start, count).filter((line) => line >= first && line <= last);
    if (lines.length === 0) {
      continue;
    }
    if (lines.length === count) {
      const whole = wholeHunk(hunk);
      selection.removed.push(...whole.removed);
      selection.added.push(...whole.added);
    } else if (side === 'old') {
      selection.removed.push(...lines);
    } else {
      selection.added.push(...lines);
    }
  }
  return selection;
}

/** The changes within lines `first`…`last` of the unified document. */
export function selectionInUnified(
  lines: readonly UnifiedLine[],
  first: number,
  last: number,
): LineSelection {
  const selection: LineSelection = { removed: [], added: [] };
  for (const line of lines.slice(first - 1, last)) {
    if (line.kind === 'deleted' && line.oldNumber !== null) {
      selection.removed.push(line.oldNumber);
    } else if (line.kind === 'added' && line.newNumber !== null) {
      selection.added.push(line.newNumber);
    }
  }
  return selection;
}

/** The lines an editor selection covers; a selection ending at the start of a line leaves that line out. */
export function selectedLineRange(selection: {
  startLineNumber: number;
  startColumn: number;
  endLineNumber: number;
  endColumn: number;
}): [number, number] | null {
  if (
    selection.startLineNumber === selection.endLineNumber &&
    selection.startColumn === selection.endColumn
  ) {
    return null;
  }
  const last =
    selection.endColumn === 1 && selection.endLineNumber > selection.startLineNumber
      ? selection.endLineNumber - 1
      : selection.endLineNumber;
  return [selection.startLineNumber, last];
}
