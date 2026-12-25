import { hunkRanges, type Hunk } from '../diff/hunks';
import type { Direction } from '../diff/navigation';
import { lineOffset, lineStarts, type TextReplacement } from '../diff/revert';

export type ConflictSideName = 'head' | 'incoming';

/** What replaces a conflict in the file: one side's lines, or both, HEAD's first. */
export type ConflictChoice = ConflictSideName | 'both';

/** A half-open interval `[start, end)` of 1-based lines. */
export interface LineRange {
  start: number;
  end: number;
}

/** One conflict that git left in a file between its markers. */
export interface Conflict {
  /** The whole block, markers included. */
  block: LineRange;
  /** The lines of each side between the markers. */
  head: LineRange;
  incoming: LineRange;
  /** What git wrote after the markers: `HEAD`, and the merged branch or the applied commit. */
  headLabel: string;
  incomingLabel: string;
}

const lineBreak = /\r\n|\r|\n/;
const endsWithBreak = /(?:\r\n|\r|\n)$/;

const startMarker = /^<{7,}(?= |$)/;

/** The label after a marker of exactly `size` characters, or null when the line is not that marker. */
function markerLabel(line: string, character: string, size: number): string | null {
  const marker = character.repeat(size);
  if (line !== marker && !line.startsWith(`${marker} `)) {
    return null;
  }
  return line.slice(size + 1).trim();
}

/**
 * The conflicts of a file as `git merge` writes them, also with the common ancestor between the sides
 * (`merge.conflictStyle` diff3 and zdiff3), which belongs to neither side. The markers of a block are equally long:
 * seven characters, or what the attribute `conflict-marker-size` says. Longer ones inside a block are conflicts of the
 * ancestor itself. A block without all of its markers is plain text: the user is editing it.
 */
export function parseConflicts(text: string): Conflict[] {
  const conflicts: Conflict[] = [];
  let open: {
    start: number;
    size: number;
    label: string;
    ancestor: number | null;
    separator: number | null;
  } | null = null;
  for (const [index, content] of text.split(lineBreak).entries()) {
    const line = index + 1;
    const size = startMarker.exec(content)?.[0].length;
    if (size !== undefined && (open === null || size <= open.size)) {
      open = { start: line, size, label: content.slice(size).trim(), ancestor: null, separator: null };
      continue;
    }
    if (open === null) {
      continue;
    }
    if (open.separator === null) {
      if (open.ancestor === null && markerLabel(content, '|', open.size) !== null) {
        open.ancestor = line;
      } else if (content === '='.repeat(open.size)) {
        open.separator = line;
      }
      continue;
    }
    const ended = markerLabel(content, '>', open.size);
    if (ended !== null) {
      conflicts.push({
        block: { start: open.start, end: line + 1 },
        head: { start: open.start + 1, end: open.ancestor ?? open.separator },
        incoming: { start: open.separator + 1, end: line },
        headLabel: open.label,
        incomingLabel: ended,
      });
      open = null;
    }
  }
  return conflicts;
}

/** The conflict to act on when the cursor is on `line`: the one around it, else the next one, else the last one. */
export function conflictAt(conflicts: readonly Conflict[], line: number): number | null {
  const next = conflicts.findIndex(({ block }) => line < block.end);
  return next >= 0 ? next : conflicts.length === 0 ? null : conflicts.length - 1;
}

/** The conflict F7 or Shift+F7 goes to from `line`, or null past the last or the first one. */
export function conflictFrom(
  conflicts: readonly Conflict[],
  line: number,
  direction: Direction,
): number | null {
  const index =
    direction === 1
      ? conflicts.findIndex(({ block }) => block.start > line)
      : conflicts.findLastIndex(({ block }) => block.end <= line);
  return index < 0 ? null : index;
}

/** The whole text of each version of the file. */
export type ConflictTexts = Record<ConflictSideName, string>;

/**
 * The edit that puts the chosen lines in the place of a conflict of `text`. git ends every line before a marker with a
 * line break: at the end of the file it is left out again when the last version taken there has none.
 */
export function resolveConflict(
  text: string,
  conflict: Conflict,
  choice: ConflictChoice,
  versions: ConflictTexts,
): TextReplacement {
  const starts = lineStarts(text);
  const offset = (line: number) => lineOffset(starts, text, line);
  const lines = ({ start, end }: LineRange) => text.slice(offset(start), offset(end));
  const end = offset(conflict.block.end);
  const taken = (choice === 'both' ? (['head', 'incoming'] as const) : [choice]).filter(
    (side) => conflict[side].end > conflict[side].start,
  );
  const last = taken.at(-1);
  const joined = taken.map((side) => lines(conflict[side])).join('');
  return {
    start: offset(conflict.block.start),
    end,
    text:
      end === text.length && last !== undefined && !endsWithBreak.test(versions[last])
        ? joined.replace(endsWithBreak, '')
        : joined,
  };
}

/**
 * The text with every conflict replaced by one side's lines, to compare with that side's version of the file: what
 * differs then are the other side's clean changes and the user's edits, not the conflicts.
 */
export function withSideTaken(
  text: string,
  conflicts: readonly Conflict[],
  side: ConflictSideName,
  versions: ConflictTexts,
): string {
  let result = '';
  let next = 0;
  for (const conflict of conflicts) {
    const { start, end, text: lines } = resolveConflict(text, conflict, side, versions);
    result += text.slice(next, start) + lines;
    next = end;
  }
  return result + text.slice(next);
}

/** A difference between a side and the file; `conflict` is the index of the conflict it belongs to, or null. */
export interface MergeHunk {
  hunk: Hunk;
  conflict: number | null;
}

/** The hunk of two half-open line ranges; git places an empty side after the line before it. */
function hunkOf(old: LineRange, current: LineRange): Hunk {
  const oldCount = old.end - old.start;
  const newCount = current.end - current.start;
  return {
    oldStart: oldCount === 0 ? old.start - 1 : old.start,
    oldCount,
    newStart: newCount === 0 ? current.start - 1 : current.start,
    newCount,
  };
}

/**
 * The differences between a side (old) and the file with its conflicts (new). `hunks` are git's between the side and
 * {@link withSideTaken}, whose lines are numbered without the conflicts' other lines: this moves them to the lines of
 * the file and adds a hunk for every conflict. A hunk that touches a conflict becomes part of it.
 */
export function mergeHunks(
  hunks: readonly Hunk[],
  conflicts: readonly Conflict[],
  side: ConflictSideName,
): MergeHunk[] {
  const ranges = hunks.map(hunkRanges);
  const merged: MergeHunk[] = [];
  let next = 0;
  /** Line in the side minus line in the compared text, after the hunks passed so far. */
  let toSide = 0;
  /** Line in the file minus line in the compared text, after the conflicts passed so far. */
  let toFile = 0;
  /** End of what the last conflict covers, in the compared text and in the file. */
  let covered = { compared: 1, file: 1 };

  const addClean = (before: number) => {
    for (let range = ranges[next]; range !== undefined && range.newEnd < before; range = ranges[next]) {
      merged.push({
        hunk: hunkOf(
          { start: range.oldStart, end: range.oldEnd },
          { start: range.newStart + toFile, end: range.newEnd + toFile },
        ),
        conflict: null,
      });
      toSide = range.oldEnd - range.newEnd;
      next += 1;
    }
  };

  for (const [index, { block, ...sides }] of conflicts.entries()) {
    const start = block.start - toFile;
    const end = start + (sides[side].end - sides[side].start);
    addClean(start);
    let from = start;
    let to = end;
    const oldOffset = toSide;
    for (let range = ranges[next]; range !== undefined && range.newStart <= end; range = ranges[next]) {
      from = Math.min(from, range.newStart);
      to = Math.max(to, range.newEnd);
      toSide = range.oldEnd - range.newEnd;
      next += 1;
    }
    from = Math.max(from, covered.compared);
    to = Math.max(to, from);
    const fileStart = Math.max(block.start - (start - from), covered.file);
    const file = { start: fileStart, end: Math.max(block.end + Math.max(0, to - end), fileStart) };
    merged.push({ hunk: hunkOf({ start: from + oldOffset, end: to + toSide }, file), conflict: index });
    toFile = block.end - end;
    covered = { compared: to, file: file.end };
  }
  addClean(Number.POSITIVE_INFINITY);
  return merged;
}
