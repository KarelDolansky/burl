import { diffChars, diffWordsWithSpace } from 'diff';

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

/** Added and removed words or characters above which a line counts as changed as a whole; bounds the search. */
const maxLineEdits = 200;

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

/** The changed parts of an old line and the new line it is paired with (1-based numbers). */
export type PartsOfPair = (oldLine: number, newLine: number) => ChangedParts;

/** Finds the changed parts of pairs of lines of two texts when they are asked for, each pair once. */
export function partsOfPairs(
  oldLines: readonly string[],
  newLines: readonly string[],
  mode: HighlightMode,
): PartsOfPair {
  const found = new Map<number, ChangedParts>();
  return (oldLine, newLine) => {
    const known = found.get(oldLine);
    if (known !== undefined) {
      return known;
    }
    const parts = intralineRanges(oldLines[oldLine - 1] ?? '', newLines[newLine - 1] ?? '', mode);
    found.set(oldLine, parts);
    return parts;
  };
}
