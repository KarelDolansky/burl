import { hunkRanges, type Hunk } from './hunks';

export type UnifiedLineKind = 'context' | 'deleted' | 'added';

export interface UnifiedLine {
  kind: UnifiedLineKind;
  /** Line number on the old side; `null` for added lines. */
  oldNumber: number | null;
  /** Line number on the new side; `null` for deleted lines. */
  newNumber: number | null;
}

export interface UnifiedHunk {
  /** First line of the hunk in the unified document (1-based). */
  start: number;
  /** Lines of the hunk in the unified document: deleted lines first, then added ones. */
  count: number;
  /** Index of the hunk in the original list. */
  index: number;
}

export interface UnifiedDocument {
  text: string;
  lines: UnifiedLine[];
  hunks: UnifiedHunk[];
}

/**
 * The unified view of a diff: the new file with each hunk's deleted lines inserted before its added lines. Line
 * numbers of both sides are kept per line for the gutter.
 */
export function buildUnified(
  oldLines: readonly string[],
  newLines: readonly string[],
  hunks: readonly Hunk[],
): UnifiedDocument {
  const text: string[] = [];
  const lines: UnifiedLine[] = [];
  const unifiedHunks: UnifiedHunk[] = [];
  let oldNext = 1;
  let newNext = 1;

  const context = (until: number) => {
    while (newNext < until) {
      text.push(newLines[newNext - 1] ?? '');
      lines.push({ kind: 'context', oldNumber: oldNext, newNumber: newNext });
      oldNext += 1;
      newNext += 1;
    }
  };

  hunks.forEach((hunk, index) => {
    const ranges = hunkRanges(hunk);
    context(ranges.newStart);
    const start = lines.length + 1;
    for (let line = ranges.oldStart; line < ranges.oldEnd; line += 1) {
      text.push(oldLines[line - 1] ?? '');
      lines.push({ kind: 'deleted', oldNumber: line, newNumber: null });
    }
    for (let line = ranges.newStart; line < ranges.newEnd; line += 1) {
      text.push(newLines[line - 1] ?? '');
      lines.push({ kind: 'added', oldNumber: null, newNumber: line });
    }
    unifiedHunks.push({ start, count: lines.length + 1 - start, index });
    oldNext = ranges.oldEnd;
    newNext = ranges.newEnd;
  });
  context(newLines.length + 1);

  return { text: text.join('\n'), lines, hunks: unifiedHunks };
}

/** Splits text into lines the way an editor shows them: a final line break does not start another line. */
export function splitLines(text: string): string[] {
  if (text === '') {
    return [];
  }
  const lines = text.split(/\r\n|\r|\n/);
  if (lines.at(-1) === '') {
    lines.pop();
  }
  return lines;
}

/** A run of context lines in the unified document that can be collapsed (1-based, inclusive). */
export interface ContextRun {
  start: number;
  length: number;
}

/**
 * Runs of context lines more than `context` lines away from every change, at least two lines long. A run at the
 * start or end of the document keeps context only on its inner side.
 */
export function collapsibleContextRuns(lines: readonly UnifiedLine[], context: number): ContextRun[] {
  const runs: ContextRun[] = [];
  let index = 0;
  while (index < lines.length) {
    if (lines[index]?.kind !== 'context') {
      index += 1;
      continue;
    }
    const first = index;
    while (index < lines.length && lines[index]?.kind === 'context') {
      index += 1;
    }
    const start = first + (first > 0 ? context : 0);
    const end = index - 1 - (index < lines.length ? context : 0);
    if (end - start + 1 >= 2) {
      runs.push({ start: start + 1, length: end - start + 1 });
    }
  }
  return runs;
}
