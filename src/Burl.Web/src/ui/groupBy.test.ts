import { describe, expect, it } from 'vitest';
import { groupBy } from './groupBy';

describe('groupBy', () => {
  it('keeps the order of the keys and of the items', () => {
    const groups = groupBy(['pear', 'apple', 'plum', 'avocado'], (name) => name.charAt(0));

    expect([...groups]).toEqual([
      ['p', ['pear', 'plum']],
      ['a', ['apple', 'avocado']],
    ]);
  });
});
