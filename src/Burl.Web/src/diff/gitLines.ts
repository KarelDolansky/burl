import type { Hunk } from './hunks';
import type { LineSelection } from './lineSelection';

/**
 * The numbers git gives the lines of a text. git ends a line only at LF, the editor also at a CR alone, so one line of
 * git can be several lines of the editor. The element at `n - 1` is the first editor line of git's line `n`; one more
 * element follows for the end of the text. Null when both count the same lines.
 */
export type GitLines = readonly number[] | null;

export function gitLines(text: string): GitLines {
  if (!/\r(?!\n)/.test(text)) {
    return null;
  }
  const starts = [1];
  let line = 1;
  let end = 0;
  let endsAtLf = false;
  for (const match of text.matchAll(/\r\n|\r|\n/g)) {
    line += 1;
    end = match.index + match[0].length;
    endsAtLf = match[0] !== '\r';
    if (endsAtLf) {
      starts.push(line);
    }
  }
  if (end < text.length) {
    starts.push(line + 1);
  } else if (!endsAtLf) {
    starts.push(line);
  }
  return starts;
}

/** The first editor line of git's `line`. */
function editorStart(lines: readonly number[], line: number): number {
  const last = lines.length;
  return lines[line - 1] ?? (lines[last - 1] ?? 1) + line - last;
}

/** The editor lines that show git's line `line`, end exclusive. */
export function editorLines(lines: GitLines, line: number): [number, number] {
  return lines === null ? [line, line + 1] : [editorStart(lines, line), editorStart(lines, line + 1)];
}

/** git's line that contains the editor's `line`. */
export function gitLine(lines: GitLines, line: number): number {
  if (lines === null) {
    return line;
  }
  let low = 0;
  let high = lines.length - 1;
  while (low < high) {
    const middle = (low + high + 1) >> 1;
    if ((lines[middle] ?? Number.POSITIVE_INFINITY) <= line) {
      low = middle;
    } else {
      high = middle - 1;
    }
  }
  return low + 1;
}

function editorRange(lines: GitLines, start: number, count: number): [number, number] {
  if (lines === null) {
    return [start, count];
  }
  if (count === 0) {
    return [editorStart(lines, start + 1) - 1, 0];
  }
  const first = editorStart(lines, start);
  return [first, editorStart(lines, start + count) - first];
}

/** git's hunks in the line numbers of the editor. */
export function editorHunks(hunks: Hunk[], oldText: string, newText: string): Hunk[] {
  const oldLines = gitLines(oldText);
  const newLines = gitLines(newText);
  if (oldLines === null && newLines === null) {
    return hunks;
  }
  return hunks.map((hunk) => {
    const [oldStart, oldCount] = editorRange(oldLines, hunk.oldStart, hunk.oldCount);
    const [newStart, newCount] = editorRange(newLines, hunk.newStart, hunk.newCount);
    return { oldStart, oldCount, newStart, newCount };
  });
}

/** Lines picked in the editor as git's lines, which can only be taken whole. */
export function gitSelection(selection: LineSelection, oldText: string, newText: string): LineSelection {
  const convert = (lines: GitLines, picked: number[]) =>
    lines === null ? picked : [...new Set(picked.map((line) => gitLine(lines, line)))];
  return {
    removed: convert(gitLines(oldText), selection.removed),
    added: convert(gitLines(newText), selection.added),
  };
}
