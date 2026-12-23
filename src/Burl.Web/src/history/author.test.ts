import { describe, expect, it } from 'vitest';
import { authorLane, initials } from './author';

describe('initials', () => {
  it.each([
    ['Alice Example', 'AE'],
    ['alice', 'A'],
    ['Bob van der Example', 'BE'],
    ['Zoë Ångström', 'ZÅ'],
    ['update-tool[bot]', 'UB'],
    ['  Alice   Example ', 'AE'],
    ['山田 太郎', '山太'],
    ['', '?'],
    ['---', '?'],
  ])('of %j are %j', (name, expected) => {
    expect(initials(name)).toBe(expected);
  });
});

describe('authorLane', () => {
  it('is the same for an address in other capitals', () => {
    expect(authorLane('Alice@Example.com')).toBe(authorLane('alice@example.com'));
  });

  it('spreads authors over the colours', () => {
    const lanes = new Set(
      Array.from({ length: 200 }, (_, index) => authorLane(`user${String(index)}@example.com`)),
    );

    expect([...lanes].sort()).toEqual([0, 1, 2, 3, 4, 5]);
  });
});
