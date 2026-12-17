import { describe, expect, it } from 'vitest';
import type { TreeEntry, TreeListing } from '../api/files';
import { parentOf, treeRows } from './treeRows';

function entry(path: string, kind: TreeEntry['kind'] = 'File'): TreeEntry {
  return {
    name: path.split('/').pop() ?? path,
    path,
    kind,
    objectId: '0'.repeat(40),
    size: kind === 'File' ? 1 : null,
  };
}

function listing(path: string, entries: TreeEntry[]): [string, TreeListing] {
  return [path, { commit: 'c'.repeat(40), path, entries }];
}

const listings = new Map([
  listing('', [entry('src', 'Directory'), entry('docs', 'Directory'), entry('README.md')]),
  listing('src', [entry('src/lib', 'Directory'), entry('src/main.ts')]),
  listing('src/lib', [entry('src/lib/util.ts')]),
]);

describe('treeRows', () => {
  it('shows only the top listing when nothing is expanded', () => {
    expect(treeRows(listings, new Set()).map((row) => row.entry.path)).toEqual(['src', 'docs', 'README.md']);
  });

  it('nests the entries of expanded directories with their depth', () => {
    const rows = treeRows(listings, new Set(['src', 'src/lib']));

    expect(rows.map((row) => [row.entry.path, row.depth, row.expanded])).toEqual([
      ['src', 0, true],
      ['src/lib', 1, true],
      ['src/lib/util.ts', 2, false],
      ['src/main.ts', 1, false],
      ['docs', 0, false],
      ['README.md', 0, false],
    ]);
  });

  it('marks an expanded directory whose listing has not arrived as loading', () => {
    const rows = treeRows(listings, new Set(['docs']));

    expect(rows.find((row) => row.entry.path === 'docs')).toMatchObject({ expanded: true, loading: true });
  });

  it('skips the entries of a collapsed directory even when they are loaded', () => {
    expect(treeRows(listings, new Set(['src/lib'])).map((row) => row.entry.path)).toEqual([
      'src',
      'docs',
      'README.md',
    ]);
  });

  it('names the parent directory of a path', () => {
    expect(parentOf('src/lib/util.ts')).toBe('src/lib');
    expect(parentOf('README.md')).toBe('');
  });
});
