import { describe, expect, it } from 'vitest';
import {
  selectedLineRange,
  selectionInUnified,
  selectionOnSide,
  stagingSymbol,
  wholeHunk,
} from './lineSelection';
import { buildUnified } from './unified';

const replaced = { oldStart: 2, oldCount: 2, newStart: 2, newCount: 3 };
const inserted = { oldStart: 6, oldCount: 0, newStart: 8, newCount: 1 };

describe('selectionOnSide', () => {
  it('takes a fully selected hunk whole, with the lines of the other side', () => {
    expect(selectionOnSide([replaced, inserted], 'new', 1, 4)).toEqual({ removed: [2, 3], added: [2, 3, 4] });
  });

  it('takes only the selected lines of a partly selected hunk', () => {
    expect(selectionOnSide([replaced, inserted], 'new', 3, 3)).toEqual({ removed: [], added: [3] });
    expect(selectionOnSide([replaced], 'old', 3, 9)).toEqual({ removed: [3], added: [] });
  });

  it('ignores unchanged lines and hunks without lines on the side', () => {
    expect(selectionOnSide([replaced, inserted], 'old', 4, 9)).toEqual({ removed: [], added: [] });
    expect(selectionOnSide([replaced, inserted], 'new', 8, 8)).toEqual({ removed: [], added: [8] });
  });
});

describe('selectionInUnified', () => {
  it('maps deleted and added lines of the unified document to their sides', () => {
    const document = buildUnified(['a', 'b', 'c', 'd'], ['a', 'B', 'C', 'X', 'd'], [replaced]);
    expect(selectionInUnified(document.lines, 3, 5)).toEqual({ removed: [3], added: [2, 3] });
  });
});

describe('wholeHunk', () => {
  it('lists every line of both sides', () => {
    expect(wholeHunk(replaced)).toEqual({ removed: [2, 3], added: [2, 3, 4] });
    expect(wholeHunk(inserted)).toEqual({ removed: [], added: [8] });
  });
});

describe('selectedLineRange', () => {
  it('is empty for a caret and leaves out a line the selection only touches at its start', () => {
    expect(
      selectedLineRange({ startLineNumber: 3, startColumn: 2, endLineNumber: 3, endColumn: 2 }),
    ).toBeNull();
    expect(selectedLineRange({ startLineNumber: 3, startColumn: 1, endLineNumber: 5, endColumn: 1 })).toEqual(
      [3, 4],
    );
    expect(selectedLineRange({ startLineNumber: 3, startColumn: 4, endLineNumber: 3, endColumn: 6 })).toEqual(
      [3, 3],
    );
  });
});

describe('stagingSymbol', () => {
  it('marks staging with a plus and unstaging with a minus sign', () => {
    expect(stagingSymbol('Stage')).toBe('+');
    expect(stagingSymbol('Unstage')).toBe('−');
  });
});
