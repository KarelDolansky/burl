import { diffChars, diffWordsWithSpace } from 'diff';

export type HighlightMode = 'words' | 'characters' | 'lines' | 'none';

/** A changed part of a line: 1-based columns, end exclusive (Monaco's convention). */
export interface ColumnRange {
  start: number;
  end: number;
}

/**
 * The changed parts of a paired old and new line, by words (whitespace runs count as words) or characters.
 * Returns empty lists for the modes that highlight no parts.
 */
export function intralineRanges(
  oldLine: string,
  newLine: string,
  mode: HighlightMode,
): { old: ColumnRange[]; new: ColumnRange[] } {
  if (mode === 'lines' || mode === 'none') {
    return { old: [], new: [] };
  }
  const changes = mode === 'words' ? diffWordsWithSpace(oldLine, newLine) : diffChars(oldLine, newLine);
  const result: { old: ColumnRange[]; new: ColumnRange[] } = { old: [], new: [] };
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
