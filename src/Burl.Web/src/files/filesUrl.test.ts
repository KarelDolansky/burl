import { describe, expect, it } from 'vitest';
import { parentDirectories, readFilesLocation, writeFilesLocation } from './filesUrl';

describe('files URL', () => {
  it('reads defaults when nothing is set', () => {
    expect(readFilesLocation(new URLSearchParams())).toEqual({
      rev: null,
      path: null,
      tab: 'preview',
      line: null,
      end: null,
      commit: null,
    });
  });

  it('ignores an unknown tab and a line that is not a positive whole number', () => {
    const location = readFilesLocation(new URLSearchParams('tab=blame&line=1.5'));

    expect(location.tab).toBe('preview');
    expect(location.line).toBeNull();
    expect(readFilesLocation(new URLSearchParams('line=0')).line).toBeNull();
  });

  it('round-trips a location and keeps other parameters', () => {
    const location = {
      rev: 'v1.0',
      path: 'src/a b.ts',
      tab: 'lines' as const,
      line: 42,
      end: 50,
      commit: 'abc123',
    };
    const written = writeFilesLocation(new URLSearchParams('other=1'), location);

    expect(readFilesLocation(written)).toEqual(location);
    expect(written.get('other')).toBe('1');
  });

  it('drops parameters that are back at their defaults', () => {
    const written = writeFilesLocation(
      new URLSearchParams('rev=main&path=a&tab=history&line=3&end=4&commit=x'),
      {
        rev: null,
        path: 'a',
        tab: 'preview',
        line: null,
        end: null,
        commit: null,
      },
    );

    expect(written.toString()).toBe('path=a');
  });

  it('lists the parent directories of a path', () => {
    expect(parentDirectories('a/b/c.txt')).toEqual(['a', 'a/b']);
    expect(parentDirectories('top.txt')).toEqual([]);
  });
});
