import { describe, expect, it } from 'vitest';
import { diffSpec } from '../changes/diffSides';
import { commitFiles } from './commitFiles';

const id = 'c'.repeat(40);
const parent = 'p'.repeat(40);

describe('commitFiles', () => {
  it('lists the files with their counts; binary files have none', () => {
    const { groups, counts } = commitFiles(id, parent, [
      {
        type: 'Modified',
        path: 'src/app.ts',
        originalPath: null,
        similarity: null,
        additions: 4,
        deletions: 1,
      },
      {
        type: 'Added',
        path: 'logo.png',
        originalPath: null,
        similarity: null,
        additions: null,
        deletions: null,
      },
    ]);

    expect(groups[0]?.items.map((item) => item.path)).toEqual(['src/app.ts', 'logo.png']);
    expect(counts).toEqual(new Map([['commit:src/app.ts', { additions: 4, deletions: 1 }]]));
  });

  it('compares a file with the first parent, following a rename', () => {
    const { groups } = commitFiles(id, parent, [
      {
        type: 'Renamed',
        path: 'src/helpers.ts',
        originalPath: 'src/util.ts',
        similarity: 90,
        additions: 1,
        deletions: 0,
      },
    ]);
    const item = groups[0]?.items[0];
    if (item === undefined) {
      throw new Error('no item');
    }

    expect(diffSpec(item, true)).toEqual({
      old: { rev: parent, path: 'src/util.ts', label: 'ppppppp' },
      new: { rev: id, path: 'src/helpers.ts', label: 'ccccccc' },
      hunks: 'git',
      from: parent,
      to: id,
    });
  });

  it('shows the files of a root commit as added', () => {
    const { groups } = commitFiles(id, null, [
      { type: 'Added', path: 'README.md', originalPath: null, similarity: null, additions: 3, deletions: 0 },
    ]);
    const item = groups[0]?.items[0];
    if (item === undefined) {
      throw new Error('no item');
    }

    expect(diffSpec(item, true)).toMatchObject({ old: null, hunks: 'added' });
  });
});
