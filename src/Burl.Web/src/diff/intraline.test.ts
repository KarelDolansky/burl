import { describe, expect, it } from 'vitest';
import { hunkParts, intralineRanges } from './intraline';

describe('intralineRanges', () => {
  it('finds changed words with 1-based, end-exclusive columns', () => {
    expect(intralineRanges('let total = 1;', 'let count = 2;', 'words')).toEqual({
      old: [
        { start: 5, end: 10 },
        { start: 13, end: 14 },
      ],
      new: [
        { start: 5, end: 10 },
        { start: 13, end: 14 },
      ],
    });
  });

  it('finds changed characters', () => {
    expect(intralineRanges('colour', 'color', 'characters')).toEqual({
      old: [{ start: 5, end: 6 }],
      new: [],
    });
  });

  it('highlights no parts in the line and none modes', () => {
    expect(intralineRanges('a', 'b', 'lines')).toEqual({ old: [], new: [] });
    expect(intralineRanges('a', 'b', 'none')).toEqual({ old: [], new: [] });
  });
});

/** A line of `count` words that no other seed shares. */
function words(seed: string, count: number): string {
  return Array.from({ length: count }, (_, index) => `${seed}${String(index)}`).join(' ');
}

describe('long lines', () => {
  it('finds a small change in a long line', () => {
    const line = words('a', 20_000);
    const start = line.indexOf('a5 ') + 1;

    expect(intralineRanges(line, line.replace('a5 ', 'changed '), 'words')).toEqual({
      old: [{ start, end: start + 2 }],
      new: [{ start, end: start + 'changed'.length }],
    });
  });

  it('gives up on lines with too little in common', () => {
    expect(intralineRanges(words('a', 20_000), words('b', 20_000), 'words')).toEqual({ old: [], new: [] });
    expect(intralineRanges(words('a', 20_000), words('b', 20_000), 'characters')).toEqual({
      old: [],
      new: [],
    });
  });
});

describe('hunkParts', () => {
  const hunks = [
    { oldStart: 1, oldCount: 2, newStart: 1, newCount: 2 },
    { oldStart: 4, oldCount: 1, newStart: 4, newCount: 1 },
  ];
  const oldLines = ['a 1', 'b 1', 'same', 'c 1'];
  const newLines = ['a 2', 'b 2', 'same', 'c 2'];

  it('pairs the lines of every hunk', () => {
    const parts = hunkParts(hunks, oldLines, newLines, 'words');

    expect(parts.map((hunk) => hunk.map((pair) => [pair.oldLine, pair.newLine]))).toEqual([
      [
        [1, 1],
        [2, 2],
      ],
      [[4, 4]],
    ]);
    expect(parts[1]?.[0]?.new).toEqual([{ start: 3, end: 4 }]);
  });

  it('stops when its time is over', () => {
    let time = 0;
    const parts = hunkParts(hunks, oldLines, newLines, 'words', () => (time += 100));

    expect(parts.map((hunk) => hunk.length)).toEqual([2, 0]);
  });
});
