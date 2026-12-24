import { hunkRanges, type Hunk } from './hunks';

/** Replaces `text[start, end)` with `text`, in UTF-16 offsets of the new side. */
export interface TextReplacement {
  start: number;
  end: number;
  text: string;
}

const lineBreak = /\r\n|\r|\n/g;

/** Offset where each line starts; line breaks as Monaco counts them (CRLF, CR, LF). */
export function lineStarts(text: string): number[] {
  const starts = [0];
  for (const match of text.matchAll(lineBreak)) {
    starts.push(match.index + match[0].length);
  }
  return starts;
}

/** Start of a 1-based line; a line after the last one starts at the end of the text. */
export function lineOffset(starts: readonly number[], text: string, line: number): number {
  return starts[line - 1] ?? text.length;
}

/**
 * The edit that turns a hunk's lines on the new side back into the old side's lines (4.9 revert arrows). Lines
 * include their line breaks, as in git, so a line without a final line break stays distinct. Line breaks taken from
 * the old side are written as `eol`, the new side's style. A diff that ignores whitespace also ignores a missing final
 * line break: lines put back after such a last line start on a line of their own.
 */
export function revertHunk(hunk: Hunk, oldText: string, newText: string, eol: string): TextReplacement {
  const ranges = hunkRanges(hunk);
  const oldStarts = lineStarts(oldText);
  const newStarts = lineStarts(newText);
  const restored = oldText.slice(
    lineOffset(oldStarts, oldText, ranges.oldStart),
    lineOffset(oldStarts, oldText, ranges.oldEnd),
  );
  const start = lineOffset(newStarts, newText, ranges.newStart);
  const continuesLastLine = restored !== '' && start > 0 && !/[\r\n]/.test(newText.charAt(start - 1));
  return {
    start,
    end: lineOffset(newStarts, newText, ranges.newEnd),
    text: (continuesLastLine ? eol : '') + restored.replace(lineBreak, eol),
  };
}

/** Applies a replacement to a string; for tests and callers without an editor model. */
export function applyReplacement(text: string, replacement: TextReplacement): string {
  return text.slice(0, replacement.start) + replacement.text + text.slice(replacement.end);
}
