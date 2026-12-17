import { describe, expect, it } from 'vitest';
import { isScoped, readScope, targetSearch, withinPaths } from './scope';

describe('targetSearch and readScope', () => {
  it('carry a burl diff target through the URL', () => {
    const search = targetSearch({
      staged: false,
      revision: 'c4653c6aa1b2c3d4e5f60718293a4b5c6d7e8f90',
      revisionLabel: 'HEAD~2',
      paths: ['src', 'README.md'],
    });

    const scope = readScope(new URLSearchParams(search));

    expect(scope).toEqual({
      staged: false,
      rev: 'c4653c6aa1b2c3d4e5f60718293a4b5c6d7e8f90',
      label: 'HEAD~2',
      paths: ['src', 'README.md'],
    });
    expect(isScoped(scope)).toBe(true);
  });

  it('leave the URL empty without a target and mark only the staged focus', () => {
    expect(targetSearch(null)).toBe('');
    expect(targetSearch({ staged: false, revision: null, revisionLabel: null, paths: [] })).toBe('');
    const staged = readScope(
      new URLSearchParams(targetSearch({ staged: true, revision: null, revisionLabel: null, paths: [] })),
    );
    expect(staged).toEqual({ staged: true, rev: null, label: null, paths: [] });
    expect(isScoped(staged)).toBe(false);
  });
});

describe('withinPaths', () => {
  it('matches the path itself, files below a directory and a collapsed directory holding a limit', () => {
    expect(withinPaths('src/app.ts', ['src'])).toBe(true);
    expect(withinPaths('src/app.ts', ['src/app.ts'])).toBe(true);
    expect(withinPaths('src-old/app.ts', ['src'])).toBe(false);
    expect(withinPaths('notes/', ['notes/todo.md'])).toBe(true);
    expect(withinPaths('anything', [])).toBe(true);
  });
});
