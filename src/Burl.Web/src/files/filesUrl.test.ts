import { describe, expect, it } from 'vitest';
import { parentDirectories, readFilesLocation, writeFilesLocation } from './filesUrl';

describe('files URL', () => {
  it('reads defaults when nothing is set', () => {
    expect(readFilesLocation(new URLSearchParams())).toEqual({
      rev: null,
      path: null,
      tab: 'preview',
      commit: null,
    });
  });

  it('round-trips a location and keeps other parameters', () => {
    const location = { rev: 'v1.0', path: 'src/a b.ts', tab: 'history' as const, commit: 'abc123' };
    const written = writeFilesLocation(new URLSearchParams('other=1'), location);

    expect(readFilesLocation(written)).toEqual(location);
    expect(written.get('other')).toBe('1');
  });

  it('drops parameters that are back at their defaults', () => {
    const written = writeFilesLocation(new URLSearchParams('rev=main&path=a&tab=history&commit=x'), {
      rev: null,
      path: 'a',
      tab: 'preview',
      commit: null,
    });

    expect(written.toString()).toBe('path=a');
  });

  it('lists the parent directories of a path', () => {
    expect(parentDirectories('a/b/c.txt')).toEqual(['a', 'a/b']);
    expect(parentDirectories('top.txt')).toEqual([]);
  });
});
