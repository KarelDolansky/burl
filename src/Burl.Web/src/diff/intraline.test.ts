import { describe, expect, it } from 'vitest';
import { intralineRanges, partsOfPairs } from './intraline';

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

describe('partsOfPairs', () => {
  it('finds the changed parts of the lines asked for', () => {
    const partsOf = partsOfPairs(['a 1', 'gone', 'b 1'], ['a 2', 'b 2'], 'words');

    expect(partsOf(3, 2)).toEqual({ old: [{ start: 3, end: 4 }], new: [{ start: 3, end: 4 }] });
  });

  it('compares a pair once', () => {
    const partsOf = partsOfPairs(['a 1'], ['a 2'], 'words');

    expect(partsOf(1, 1)).toBe(partsOf(1, 1));
  });
});
