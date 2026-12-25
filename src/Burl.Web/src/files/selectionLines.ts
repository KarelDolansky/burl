import { gitLine, type GitLines } from '../diff/gitLines';

/** A range of whole lines, from 1. */
export interface LineRange {
  start: number;
  end: number;
}

/**
 * The lines a selection covers: an empty selection is its line; a selection that ends at the start of a line does not
 * include that line.
 */
export function selectionLines(selection: {
  startLineNumber: number;
  endLineNumber: number;
  endColumn: number;
}): LineRange {
  const end =
    selection.endLineNumber > selection.startLineNumber && selection.endColumn === 1
      ? selection.endLineNumber - 1
      : selection.endLineNumber;
  return { start: selection.startLineNumber, end };
}

/** The lines of git that contain a range of the editor's lines. */
export function gitRange(numbers: GitLines, range: LineRange): LineRange {
  return { start: gitLine(numbers, range.start), end: gitLine(numbers, range.end) };
}
