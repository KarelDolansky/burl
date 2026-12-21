import { describe, expect, it } from 'vitest';
import { commitRange, compareSearch, readCompare } from './compareUrl';

describe('compare URL', () => {
  it('reads both revisions and the mode, three-dot by default', () => {
    expect(readCompare(new URLSearchParams('a=main&b=feature/x&mode=two-dot'))).toEqual({
      a: 'main',
      b: 'feature/x',
      mode: 'TwoDot',
    });
    expect(readCompare(new URLSearchParams('a=%20&b=v1.0'))).toEqual({
      a: null,
      b: 'v1.0',
      mode: 'ThreeDot',
    });
  });

  it('writes what it reads', () => {
    const target = { a: 'HEAD~2', b: 'main', mode: 'TwoDot' } as const;

    expect(compareSearch(target).toString()).toBe('a=HEAD%7E2&b=main&mode=two-dot');
    expect(readCompare(compareSearch(target))).toEqual(target);
    expect(compareSearch({ a: null, b: null, mode: 'ThreeDot' }).toString()).toBe('mode=three-dot');
  });

  it('lists the commits of b for three-dot and of both sides for two-dot', () => {
    expect(commitRange('main', 'feature', 'ThreeDot')).toBe('main..feature');
    expect(commitRange('main', 'feature', 'TwoDot')).toBe('main...feature');
  });
});
