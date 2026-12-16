import { describe, expect, it } from 'vitest';
import { buildUnified, collapsibleContextRuns, splitLines } from './unified';

describe('buildUnified', () => {
  it('inserts deleted lines before added ones and keeps both line numbers', () => {
    const document = buildUnified(
      ['a', 'b', 'c', 'd'],
      ['a', 'B', 'c', 'd', 'e'],
      [
        { oldStart: 2, oldCount: 1, newStart: 2, newCount: 1 },
        { oldStart: 4, oldCount: 0, newStart: 5, newCount: 1 },
      ],
    );

    expect(document.text).toBe('a\nb\nB\nc\nd\ne');
    expect(document.lines.map((line) => [line.kind, line.oldNumber, line.newNumber])).toEqual([
      ['context', 1, 1],
      ['deleted', 2, null],
      ['added', null, 2],
      ['context', 3, 3],
      ['context', 4, 4],
      ['added', null, 5],
    ]);
    expect(document.hunks).toEqual([
      { start: 2, count: 2, index: 0 },
      { start: 6, count: 1, index: 1 },
    ]);
  });

  it('shows a deleted file as deleted lines only', () => {
    const document = buildUnified(['x', 'y'], [], [{ oldStart: 1, oldCount: 2, newStart: 0, newCount: 0 }]);

    expect(document.lines.map((line) => line.kind)).toEqual(['deleted', 'deleted']);
  });
});

describe('splitLines', () => {
  it('does not count a final line break as a line', () => {
    expect(splitLines('a\r\nb\n')).toEqual(['a', 'b']);
    expect(splitLines('a\n\n')).toEqual(['a', '']);
    expect(splitLines('')).toEqual([]);
  });
});

describe('collapsibleContextRuns', () => {
  it('keeps context next to changes and skips short runs', () => {
    const kinds = [
      'context',
      'context',
      'context',
      'context',
      'context',
      'added',
      'context',
      'context',
      'deleted',
      'context',
      'context',
      'context',
    ] as const;
    const lines = kinds.map((kind) => ({ kind, oldNumber: null, newNumber: null }));

    expect(collapsibleContextRuns(lines, 1)).toEqual([
      { start: 1, length: 4 },
      { start: 11, length: 2 },
    ]);
  });
});
