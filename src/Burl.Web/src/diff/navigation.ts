import type { Hunk } from '../api/repositories';
export type Direction = 1 | -1;

export type NavigationStep =
  | { kind: 'change'; index: number }
  | { kind: 'hint'; direction: Direction }
  | { kind: 'file'; direction: Direction };

/**
 * One F7 / Shift+F7 step (4.9). Moves to the next or previous change; past the last (or first) change it first
 * shows a "next file" hint, and the same key again moves to the next (or previous) file. A file without changes
 * moves on at once.
 */
export function navigationStep(
  current: number | null,
  total: number,
  direction: Direction,
  pendingHint: Direction | null,
): NavigationStep {
  if (total === 0) {
    return { kind: 'file', direction };
  }
  const next = current === null ? (direction === 1 ? 0 : total - 1) : current + direction;
  if (next >= 0 && next < total) {
    return { kind: 'change', index: next };
  }
  return pendingHint === direction ? { kind: 'file', direction } : { kind: 'hint', direction };
}

/** The position among the changes that are left, or null without one. */
export function shownIndex(index: number | null, total: number): number | null {
  return index === null || total === 0 ? null : Math.min(index, total - 1);
}

/** The new-side line of the current change, else of the first change, else the first line. */
export function editorLine(hunks: Hunk[], index: number | null): number {
  const hunk = hunks[index ?? 0];
  return hunk === undefined ? 1 : Math.max(1, hunk.newStart);
}
