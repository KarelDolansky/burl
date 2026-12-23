import { topOfLine } from './editorTools';
import {
  hunkKind,
  noConflicts,
  type ConflictHunks,
  type Hunk,
  type HunkKind,
  type HunkRanges,
} from './hunks';
import type { Editor } from './useDiffEditor';

export const gutterWidth = 56;

/** The band of one hunk between two editors, in gutter coordinates. */
export interface Ribbon {
  /** Index of the hunk. */
  key: number;
  d: string;
  kind: HunkKind | 'conflict';
  /** Middle of the hunk's lines on the left and on the right editor. */
  oldMiddle: number;
  newMiddle: number;
}

function ribbonPath(oldTop: number, oldBottom: number, newTop: number, newBottom: number): string {
  const middle = String(gutterWidth / 2);
  const right = String(gutterWidth);
  return (
    `M0,${String(oldTop)} C${middle},${String(oldTop)} ${middle},${String(newTop)} ${right},${String(newTop)} ` +
    `L${right},${String(newBottom)} C${middle},${String(newBottom)} ${middle},${String(oldBottom)} 0,${String(oldBottom)} Z`
  );
}

/** The ribbons of the hunks that are at least partly inside the editors' visible range. */
export function measureRibbons(
  oldEditor: Editor,
  newEditor: Editor,
  hunks: readonly Hunk[],
  ranges: readonly HunkRanges[],
  conflicts: ConflictHunks = noConflicts,
): Ribbon[] {
  if (oldEditor.getModel() === null || newEditor.getModel() === null) {
    return [];
  }
  const oldScroll = oldEditor.getScrollTop();
  const newScroll = newEditor.getScrollTop();
  const height = Math.max(oldEditor.getLayoutInfo().height, newEditor.getLayoutInfo().height);
  return hunks.flatMap((hunk, index) => {
    const range = ranges[index];
    if (range === undefined) {
      return [];
    }
    const oldTop = topOfLine(oldEditor, range.oldStart) - oldScroll;
    const oldBottom = topOfLine(oldEditor, range.oldEnd) - oldScroll;
    const newTop = topOfLine(newEditor, range.newStart) - newScroll;
    const newBottom = topOfLine(newEditor, range.newEnd) - newScroll;
    if (Math.max(oldBottom, newBottom) < 0 || Math.min(oldTop, newTop) > height) {
      return [];
    }
    return [
      {
        key: index,
        d: ribbonPath(oldTop, oldBottom, newTop, newBottom),
        kind: conflicts.has(index) ? 'conflict' : hunkKind(hunk),
        oldMiddle: (oldTop + oldBottom) / 2,
        newMiddle: (newTop + newBottom) / 2,
      },
    ];
  });
}
