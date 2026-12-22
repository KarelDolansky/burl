import { describe, expect, it } from 'vitest';
import type { FileChange, StatusEntry } from '../api/repositories';
import {
  badgeLetter,
  expandUntracked,
  groupChanges,
  limitToPaths,
  pathsOf,
  revisionGroup,
  splitPath,
} from './changeGroups';

function changed(path: string, index: FileChange, worktree: FileChange): StatusEntry {
  return { kind: 'Changed', path, index, worktree };
}

describe('groupChanges', () => {
  it('puts each path in the groups of the sides that changed it', () => {
    const groups = groupChanges([
      changed('both.txt', 'Modified', 'Modified'),
      changed('staged.txt', 'Added', 'Unmodified'),
      changed('unstaged.txt', 'Unmodified', 'Deleted'),
      { kind: 'Untracked', path: 'new/', isDirectory: true },
      { kind: 'Unmerged', path: 'conflict.txt', conflict: 'BothModified' },
      { kind: 'Ignored', path: 'build/' },
    ]);

    expect(groups.map((group) => [group.id, group.items.map((item) => `${item.type}:${item.path}`)])).toEqual(
      [
        ['conflicts', ['Conflict:conflict.txt']],
        ['staged', ['Modified:both.txt', 'Added:staged.txt']],
        ['unstaged', ['Modified:both.txt', 'Deleted:unstaged.txt']],
        ['untracked', ['Untracked:new/']],
      ],
    );
    expect(groups[3]?.items[0]?.isDirectory).toBe(true);
  });

  it('keeps the original path only on the side that renamed', () => {
    const [staged, unstaged] = groupChanges([
      {
        kind: 'RenamedOrCopied',
        path: 'b.txt',
        originalPath: 'a.txt',
        index: 'Renamed',
        worktree: 'Modified',
      },
    ]);

    expect(staged?.items[0]).toMatchObject({ type: 'Renamed', originalPath: 'a.txt', key: 'staged:b.txt' });
    expect(unstaged?.items[0]).toMatchObject({ type: 'Modified', originalPath: null, key: 'unstaged:b.txt' });
  });

  it('leaves out empty groups', () => {
    expect(groupChanges([])).toEqual([]);
  });
});

describe('badgeLetter', () => {
  it('uses git letters and ? for untracked', () => {
    expect(
      ['Modified', 'Added', 'Deleted', 'Renamed', 'Conflict', 'Untracked'].map((type) =>
        badgeLetter(type as never),
      ),
    ).toEqual(['M', 'A', 'D', 'R', 'U', '?']);
  });
});

describe('splitPath', () => {
  it('splits name and directory, also of a collapsed directory', () => {
    expect(splitPath('src/app/main.ts')).toEqual({ name: 'main.ts', directory: 'src/app' });
    expect(splitPath('README.md')).toEqual({ name: 'README.md', directory: '' });
    expect(splitPath('new/deep/')).toEqual({ name: 'deep', directory: 'new' });
  });
});

describe('expandUntracked', () => {
  it('lists the files of an expanded directory under it', () => {
    const groups = groupChanges([
      { kind: 'Untracked', path: 'new/', isDirectory: true },
      { kind: 'Untracked', path: 'other.txt' },
    ]);

    const [untracked] = expandUntracked(groups, new Map([['new/', ['new/a.txt', 'new/deep/b.txt']]]));

    expect(untracked?.items.map((item) => [item.key, item.parent])).toEqual([
      ['untracked:new/', undefined],
      ['untracked:new/a.txt', 'new/'],
      ['untracked:new/deep/b.txt', 'new/'],
      ['untracked:other.txt', undefined],
    ]);
  });
});

describe('revisionGroup', () => {
  it('lists the files against a revision as one group that knows the revision', () => {
    const revision = { rev: 'c4653c6aa', label: 'HEAD~1' };

    const groups = revisionGroup(
      [
        { type: 'Renamed', path: 'b.txt', originalPath: 'a.txt', similarity: 100 },
        { type: 'Unmerged', path: 'c.txt' },
      ],
      revision,
    );

    expect(groups).toHaveLength(1);
    expect(groups[0]?.label).toBe('Since HEAD~1');
    expect(groups[0]?.items.map((item) => [item.key, item.type, item.originalPath, item.revision])).toEqual([
      ['revision:b.txt', 'Renamed', 'a.txt', revision],
      ['revision:c.txt', 'Conflict', null, revision],
    ]);
    expect(revisionGroup([], revision)).toEqual([]);
  });
});

describe('pathsOf', () => {
  it('names both files of a rename and only the new one of a copy', () => {
    const [group] = revisionGroup(
      [
        { type: 'Renamed', path: 'b.txt', originalPath: 'a.txt', similarity: 100 },
        { type: 'Copied', path: 'c.txt', originalPath: 'a.txt', similarity: 100 },
        { type: 'Modified', path: 'd.txt' },
      ],
      { rev: 'c4653c6aa', label: 'HEAD~1' },
    );

    expect(group?.items.map(pathsOf)).toEqual([['b.txt', 'a.txt'], ['c.txt'], ['d.txt']]);
  });
});

describe('limitToPaths', () => {
  it('keeps items within the paths, also renamed away from them, and drops empty groups', () => {
    const groups = groupChanges([
      changed('src/app.ts', 'Modified', 'Unmodified'),
      {
        kind: 'RenamedOrCopied',
        path: 'lib/moved.ts',
        originalPath: 'src/old.ts',
        index: 'Renamed',
        worktree: 'Unmodified',
      },
      changed('README.md', 'Unmodified', 'Modified'),
    ]);

    const limited = limitToPaths(groups, ['src']);

    expect(limited.map((group) => [group.id, group.items.map((item) => item.path)])).toEqual([
      ['staged', ['src/app.ts', 'lib/moved.ts']],
    ]);
    expect(limitToPaths(groups, [])).toBe(groups);
  });
});
