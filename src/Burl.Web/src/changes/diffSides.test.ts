import { describe, expect, it } from 'vitest';
import type { ChangeItem } from './changeGroups';
import { conflictSides, diffSpec } from './diffSides';

function item(
  group: ChangeItem['group'],
  type: ChangeItem['type'],
  originalPath: string | null = null,
): ChangeItem {
  return { key: `${group}:b.txt`, group, path: 'b.txt', originalPath, type, isDirectory: false };
}

describe('diffSpec', () => {
  it('compares HEAD with the index for staged changes, following renames', () => {
    expect(diffSpec(item('staged', 'Renamed', 'a.txt'), true)).toEqual({
      old: { rev: 'HEAD', path: 'a.txt', label: 'HEAD' },
      new: { rev: 'index', path: 'b.txt', label: 'Index' },
      hunks: 'git',
      from: 'HEAD',
      to: 'index',
    });
    expect(diffSpec(item('staged', 'Added'), true).old).toBeNull();
    expect(diffSpec(item('staged', 'Deleted'), true).new).toBeNull();
  });

  it('treats staged files before the first commit as wholly added', () => {
    expect(diffSpec(item('staged', 'Added'), false)).toEqual({
      old: null,
      new: { rev: 'index', path: 'b.txt', label: 'Index' },
      hunks: 'added',
      from: 'HEAD',
      to: 'index',
    });
  });

  it('compares the index with the working tree for unstaged changes', () => {
    expect(diffSpec(item('unstaged', 'Modified'), true)).toMatchObject({
      old: { rev: 'index' },
      new: { rev: 'worktree' },
      hunks: 'git',
    });
    expect(diffSpec(item('unstaged', 'Deleted'), true).new).toBeNull();
  });

  it('shows untracked files as added and conflicts against HEAD', () => {
    expect(diffSpec(item('untracked', 'Untracked'), true)).toMatchObject({ old: null, hunks: 'added' });
    expect(diffSpec(item('conflicts', 'Conflict'), true)).toMatchObject({
      old: { rev: 'HEAD' },
      new: { rev: 'worktree' },
    });
  });

  it('compares a file that a side deleted with the common ancestor', () => {
    for (const conflict of ['DeletedByUs', 'DeletedByThem', 'BothDeleted'] as const) {
      expect(diffSpec({ ...item('conflicts', 'Conflict'), conflict }, true)).toEqual({
        old: { rev: 'conflict:base', path: 'b.txt', label: 'Common ancestor' },
        new: { rev: 'worktree', path: 'b.txt', label: 'Working tree' },
        hunks: 'git',
        from: 'conflict:base',
        to: 'worktree',
      });
    }
  });

  it('shows a conflicted file that only one side has as added', () => {
    for (const conflict of ['AddedByUs', 'AddedByThem'] as const) {
      expect(diffSpec({ ...item('conflicts', 'Conflict'), conflict }, true)).toMatchObject({
        old: null,
        new: { rev: 'worktree' },
        hunks: 'added',
      });
    }
  });

  it('compares a revision with the working tree for burl diff <rev>', () => {
    const renamed = {
      ...item('revision', 'Renamed', 'a.txt'),
      revision: { rev: 'c4653c6aa', label: 'HEAD~1' },
    };

    expect(diffSpec(renamed, true)).toEqual({
      old: { rev: 'c4653c6aa', path: 'a.txt', label: 'HEAD~1' },
      new: { rev: 'worktree', path: 'b.txt', label: 'Working tree' },
      hunks: 'git',
      from: 'c4653c6aa',
      to: 'worktree',
    });
    expect(diffSpec({ ...renamed, type: 'Deleted' }, true).new).toBeNull();
    expect(() => diffSpec(item('revision', 'Modified'), true)).toThrow('no revision');
  });
});

describe('conflictSides', () => {
  it('names both versions of a file that both sides changed or added', () => {
    for (const conflict of ['BothModified', 'BothAdded'] as const) {
      expect(conflictSides({ ...item('conflicts', 'Conflict'), conflict })).toMatchObject({
        head: { rev: 'conflict:head', path: 'b.txt' },
        incoming: { rev: 'conflict:incoming', path: 'b.txt' },
      });
    }
  });

  it('has no versions to merge when one side lacks the file, or without a conflict', () => {
    expect(conflictSides({ ...item('conflicts', 'Conflict'), conflict: 'DeletedByThem' })).toBeNull();
    expect(conflictSides(item('unstaged', 'Modified'))).toBeNull();
  });
});
