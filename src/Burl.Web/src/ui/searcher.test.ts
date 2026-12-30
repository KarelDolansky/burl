import { describe, expect, it } from 'vitest';
import { searcher } from './searcher';

describe('searcher', () => {
  it('finds every word in any of the texts, in any order and case', () => {
    expect(searcher('SIZE code')('Code font size', null)).toBe(true);
    expect(searcher('code size')('Code font', 'The size of it')).toBe(true);
    expect(searcher('code colour')('Code font size')).toBe(false);
  });

  it('does not find a word that two texts make together', () => {
    expect(searcher('fontsize')('font', 'size')).toBe(false);
  });

  it('finds everything with an empty search', () => {
    expect(searcher('')('Theme')).toBe(true);
    expect(searcher('  ')(null)).toBe(true);
  });
});
