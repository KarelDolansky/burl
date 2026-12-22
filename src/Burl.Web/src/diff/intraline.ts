import { diffChars, diffWordsWithSpace } from 'diff';
import { pairLines, type Hunk } from './hunks';

export type HighlightMode = 'words' | 'characters' | 'lines' | 'none';

/** A changed part of a line: 1-based columns, end exclusive (Monaco's convention). */
export interface ColumnRange {
  start: number;
  end: number;
}

/** The changed parts of both lines of a pair. */
export interface ChangedParts {
  old: ColumnRange[];
  new: ColumnRange[];
}

/** A paired old and new line with its changed parts. */
export interface PairParts extends ChangedParts {
  oldLine: number;
  newLine: number;
}

/** Added and removed words or characters above which a line counts as changed as a whole; bounds the search. */
const maxLineEdits = 200;

/** Time for the parts of one diff. Lines after it are highlighted whole, so a huge change does not block typing. */
const partsBudgetMs = 250;

/**
 * The changed parts of a paired old and new line, by words (whitespace runs count as words) or characters.
 * Returns empty lists for the modes that highlight no parts, and for lines with too little in common.
 */
export function intralineRanges(oldLine: string, newLine: string, mode: HighlightMode): ChangedParts {
  if (mode === 'lines' || mode === 'none') {
    return { old: [], new: [] };
  }
  const options = { maxEditLength: maxLineEdits };
  const changes =
    mode === 'words' ? diffWordsWithSpace(oldLine, newLine, options) : diffChars(oldLine, newLine, options);
  const result: ChangedParts = { old: [], new: [] };
  if (changes === undefined) {
    return result;
  }
  let oldColumn = 1;
  let newColumn = 1;
  for (const change of changes) {
    const length = change.value.length;
    if (change.added) {
      result.new.push({ start: newColumn, end: newColumn + length });
      newColumn += length;
    } else if (change.removed) {
      result.old.push({ start: oldColumn, end: oldColumn + length });
      oldColumn += length;
    } else {
      oldColumn += length;
      newColumn += length;
    }
  }
  return result;
}

/** The changed parts of the paired lines of every hunk, in the order of `hunks`, as far as the time budget goes. */
export function hunkParts(
  hunks: readonly Hunk[],
  oldLines: readonly string[],
  newLines: readonly string[],
  mode: HighlightMode,
  now: () => number = () => performance.now(),
): PairParts[][] {
  if (mode === 'lines' || mode === 'none') {
    return hunks.map(() => []);
  }
  const deadline = now() + partsBudgetMs;
  return hunks.map((hunk) => {
    const parts: PairParts[] = [];
    for (const pair of pairLines(hunk)) {
      if (now() >= deadline) {
        break;
      }
      parts.push({
        ...pair,
        ...intralineRanges(oldLines[pair.oldLine - 1] ?? '', newLines[pair.newLine - 1] ?? '', mode),
      });
    }
    return parts;
  });
}
