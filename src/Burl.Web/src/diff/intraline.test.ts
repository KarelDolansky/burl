import { describe, expect, it } from 'vitest';
import { intralineRanges } from './intraline';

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
