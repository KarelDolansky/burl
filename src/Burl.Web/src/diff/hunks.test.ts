import { describe, expect, it } from 'vitest';
import { hunkKind, hunkRanges, mapLine, pairLines, unchangedRegions, type Hunk } from './hunks';

const hunk = (oldStart: number, oldCount: number, newStart: number, newCount: number): Hunk => ({
  oldStart,
  oldCount,
  newStart,
  newCount,
});

describe('hunkRanges and hunkKind', () => {
  it('places an empty side after git’s start line', () => {
    expect(hunkRanges(hunk(3, 0, 4, 2))).toEqual({ oldStart: 4, oldEnd: 4, newStart: 4, newEnd: 6 });
    expect(hunkRanges(hunk(0, 0, 1, 1))).toEqual({ oldStart: 1, oldEnd: 1, newStart: 1, newEnd: 2 });
    expect(hunkRanges(hunk(5, 2, 4, 0))).toEqual({ oldStart: 5, oldEnd: 7, newStart: 5, newEnd: 5 });
    expect([hunkKind(hunk(3, 0, 4, 2)), hunkKind(hunk(5, 2, 4, 0)), hunkKind(hunk(2, 1, 2, 3))]).toEqual([
      'added',
      'deleted',
      'modified',
    ]);
  });
});

describe('mapLine', () => {
  // old: 10 lines. Line 3 replaced by two lines; lines 6–7 deleted; one line inserted after old line 9.
  const ranges = [hunk(3, 1, 3, 2), hunk(6, 2, 6, 0), hunk(9, 0, 9, 1)].map(hunkRanges);

  it('maps unchanged lines one to one with the offset of the hunks before them', () => {
    expect(mapLine(ranges, 1, 'old')).toBe(1);
    expect(mapLine(ranges, 4.5, 'old')).toBe(5.5);
    expect(mapLine(ranges, 8, 'old')).toBe(7);
    expect(mapLine(ranges, 10, 'old')).toBe(10);
  });

  it('stretches a position inside a hunk over the other side’s range', () => {
    expect(mapLine(ranges, 3, 'old')).toBe(3);
    expect(mapLine(ranges, 3.5, 'old')).toBe(4);
    expect(mapLine(ranges, 6.5, 'old')).toBe(7);
    expect(mapLine(ranges, 4, 'new')).toBe(3.5);
  });

  it('is the inverse in unchanged regions', () => {
    for (const position of [1, 2.25, 5, 8.5, 9.75, 12]) {
      expect(mapLine(ranges, mapLine(ranges, position, 'old'), 'new')).toBe(position);
    }
  });

  it('is the identity without hunks', () => {
    expect(mapLine([], 7.5, 'new')).toBe(7.5);
  });
});

describe('pairLines', () => {
  it('pairs the i-th lines of a modified hunk and nothing else', () => {
    expect(pairLines(hunk(4, 3, 4, 2))).toEqual([
      { oldLine: 4, newLine: 4 },
      { oldLine: 5, newLine: 5 },
    ]);
    expect(pairLines(hunk(4, 0, 5, 2))).toEqual([]);
  });
});

describe('unchangedRegions', () => {
  it('keeps context around each hunk', () => {
    // 30 old lines, one change at line 15.
    expect(unchangedRegions([hunk(15, 1, 15, 1)], 30, 4)).toEqual([
      { oldStart: 1, newStart: 1, length: 10 },
      { oldStart: 20, newStart: 20, length: 11 },
    ]);
  });

  it('follows the line offset of added and deleted lines', () => {
    expect(unchangedRegions([hunk(2, 0, 3, 5), hunk(20, 2, 24, 0)], 40, 2)).toEqual([
      { oldStart: 5, newStart: 10, length: 13 },
      { oldStart: 24, newStart: 27, length: 17 },
    ]);
  });

  it('skips stretches shorter than two lines', () => {
    expect(unchangedRegions([hunk(3, 1, 3, 1), hunk(13, 1, 13, 1)], 15, 4)).toEqual([]);
    expect(unchangedRegions([hunk(3, 1, 3, 1), hunk(14, 1, 14, 1)], 15, 4)).toEqual([
      { oldStart: 8, newStart: 8, length: 2 },
    ]);
  });
});
