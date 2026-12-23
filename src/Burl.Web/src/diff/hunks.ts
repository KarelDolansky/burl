import type { components } from '../api/schema';

export type Hunk = components['schemas']['Hunk'];
export type DiffSide = 'old' | 'new';
export type HunkKind = 'added' | 'deleted' | 'modified';

/** The indexes of the hunks that are merge conflicts; they have their own colour. */
export type ConflictHunks = ReadonlySet<number>;
export const noConflicts: ConflictHunks = new Set();

/**
 * Line ranges of a hunk as half-open intervals `[start, end)` of 1-based lines. An empty side is the point between
 * line `Start` and the next line, so `start === end === Start + 1` (git places it after line `Start`).
 */
export interface HunkRanges {
  oldStart: number;
  oldEnd: number;
  newStart: number;
  newEnd: number;
}

export function hunkRanges(hunk: Hunk): HunkRanges {
  const oldStart = hunk.oldCount === 0 ? hunk.oldStart + 1 : hunk.oldStart;
  const newStart = hunk.newCount === 0 ? hunk.newStart + 1 : hunk.newStart;
  return { oldStart, oldEnd: oldStart + hunk.oldCount, newStart, newEnd: newStart + hunk.newCount };
}

export function hunkKind(hunk: Hunk): HunkKind {
  if (hunk.oldCount === 0) {
    return 'added';
  }
  return hunk.newCount === 0 ? 'deleted' : 'modified';
}

/** The same difference seen from the other text: the old side becomes the new one. */
export function swapSides(hunk: Hunk): Hunk {
  return {
    oldStart: hunk.newStart,
    oldCount: hunk.newCount,
    newStart: hunk.oldStart,
    newCount: hunk.oldCount,
  };
}

function bounds(ranges: HunkRanges, side: DiffSide): [number, number] {
  return side === 'old' ? [ranges.oldStart, ranges.oldEnd] : [ranges.newStart, ranges.newEnd];
}

/**
 * Maps a continuous line position (line `n` spans `[n, n + 1)`) from one side to the other. Unchanged regions map
 * one to one with the offset of the hunks before them; a position inside a hunk maps linearly onto the other side's
 * range, so a scrolled view stays aligned and the hunk absorbs the difference. O(log n) over the hunks.
 */
export function mapLine(ranges: readonly HunkRanges[], position: number, from: DiffSide): number {
  const to: DiffSide = from === 'old' ? 'new' : 'old';
  let low = 0;
  let high = ranges.length - 1;
  let last = -1;
  while (low <= high) {
    const middle = (low + high) >> 1;
    const range = ranges[middle];
    if (range !== undefined && bounds(range, from)[0] <= position) {
      last = middle;
      low = middle + 1;
    } else {
      high = middle - 1;
    }
  }

  const hunk = ranges[last];
  if (hunk === undefined) {
    return position;
  }
  const [fromStart, fromEnd] = bounds(hunk, from);
  const [toStart, toEnd] = bounds(hunk, to);
  if (position < fromEnd) {
    return toStart + ((position - fromStart) * (toEnd - toStart)) / (fromEnd - fromStart);
  }
  return position - fromEnd + toEnd;
}

/** Pairs the lines of a modified hunk for intra-line highlighting: the i-th old line with the i-th new line. */
export function pairLines(hunk: Hunk): { oldLine: number; newLine: number }[] {
  if (hunkKind(hunk) !== 'modified') {
    return [];
  }
  return Array.from({ length: Math.min(hunk.oldCount, hunk.newCount) }, (_, index) => ({
    oldLine: hunk.oldStart + index,
    newLine: hunk.newStart + index,
  }));
}

/** An unchanged stretch of lines that can be collapsed, in old- and new-side line numbers (inclusive). */
export interface UnchangedRegion {
  oldStart: number;
  newStart: number;
  /** Number of lines; at least 2, since one collapsed line saves nothing. */
  length: number;
}

/**
 * Unchanged regions that are more than `context` lines away from every hunk. Both sides of an unchanged region hold
 * the same lines, so the region is described once with its start on each side.
 */
export function unchangedRegions(
  hunks: readonly Hunk[],
  oldLineCount: number,
  context: number,
): UnchangedRegion[] {
  const regions: UnchangedRegion[] = [];
  let oldNext = 1;
  let newNext = 1;
  const add = (oldFrom: number, oldTo: number, newFrom: number, keepBefore: boolean, keepAfter: boolean) => {
    const start = oldFrom + (keepBefore ? context : 0);
    const end = oldTo - (keepAfter ? context : 0);
    if (end - start + 1 >= 2) {
      regions.push({ oldStart: start, newStart: newFrom + (start - oldFrom), length: end - start + 1 });
    }
  };

  hunks.forEach((hunk, index) => {
    const ranges = hunkRanges(hunk);
    add(oldNext, ranges.oldStart - 1, newNext, index > 0, true);
    oldNext = ranges.oldEnd;
    newNext = ranges.newEnd;
  });
  add(oldNext, oldLineCount, newNext, hunks.length > 0, false);
  return regions;
}
