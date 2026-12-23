import { describe, expect, it } from 'vitest';
import type { ChangeGroupId, ChangeItem, ChangeType } from './changeGroups';
import {
  extendTo,
  neighbourOf,
  pathsOfAll,
  selectedItems,
  stashBlocker,
  toggleItem,
  type MultiSelection,
} from './changeSelection';

function item(
  path: string,
  { group = 'unstaged', type = 'Modified', ...rest }: Partial<ChangeItem> = {},
): ChangeItem {
  return { key: `${group}:${path}`, group, path, type, originalPath: null, isDirectory: false, ...rest };
}

const [a, b, c, d] = ['a', 'b', 'c', 'd'].map((path) => item(path)) as [
  ChangeItem,
  ChangeItem,
  ChangeItem,
  ChangeItem,
];
const shown = [a, b, c, d];

function keysOf(selection: MultiSelection): string[] {
  return selectedItems(shown, selection.active, selection).map((selected) => selected.path);
}

describe('change selection', () => {
  it('extends and shrinks a range from where it started', () => {
    const down = extendTo(shown, b.key, null, d);
    expect(keysOf(down)).toEqual(['b', 'c', 'd']);
    expect(down.active).toBe(d.key);

    const shrunk = extendTo(shown, d.key, down, c);
    expect(keysOf(shrunk)).toEqual(['b', 'c']);

    const up = extendTo(shown, c.key, shrunk, a);
    expect(keysOf(up)).toEqual(['a', 'b']);
  });

  it('starts at the target when nothing is selected or the start is gone', () => {
    expect(keysOf(extendTo(shown, null, null, c))).toEqual(['c']);
    expect(keysOf(extendTo(shown, 'unstaged:gone', null, c))).toEqual(['c']);
  });

  it('adds and removes single items and keeps one selected', () => {
    const two = toggleItem(shown, a.key, null, c);
    expect(keysOf(two)).toEqual(['a', 'c']);
    expect(two.active).toBe(c.key);

    const withoutActive = toggleItem(shown, c.key, two, c);
    expect(keysOf(withoutActive)).toEqual(['a']);
    expect(withoutActive.active).toBe(a.key);

    expect(keysOf(toggleItem(shown, a.key, withoutActive, a))).toEqual(['a']);
  });

  it('keeps the active item when another one is removed', () => {
    const range = extendTo(shown, a.key, null, c);
    const without = toggleItem(shown, c.key, range, a);
    expect(without.active).toBe(c.key);
    expect(keysOf(without)).toEqual(['b', 'c']);
  });

  it('holds only while its active item is selected and shown', () => {
    const range = extendTo(shown, a.key, null, c);
    expect(selectedItems(shown, d.key, range)).toEqual([d]);
    expect(selectedItems(shown, null, range)).toEqual([]);
    expect(selectedItems([a, c], c.key, range)).toEqual([a, c]);
  });

  it('names both sides of a rename and covers files by their selected directory', () => {
    const directory = item('new/', { group: 'untracked', type: 'Untracked', isDirectory: true });
    const file = item('new/one', { group: 'untracked', type: 'Untracked', parent: 'new/' });
    const renamed = item('to', { group: 'staged', type: 'Renamed', originalPath: 'from' });

    expect(pathsOfAll([directory, file, renamed])).toEqual(['new/', 'to', 'from']);
    expect(pathsOfAll([file])).toEqual(['new/one']);
    expect(pathsOfAll([a, item('a', { group: 'staged' })])).toEqual(['a']);
  });

  it('moves on to the next item that stays', () => {
    expect(neighbourOf(shown, b, [b, c])).toBe(d);
    expect(neighbourOf(shown, d, [c, d])).toBe(b);
    expect(neighbourOf(shown, a, shown)).toBeUndefined();
  });

  it.each<[string, ChangeGroupId, ChangeType, boolean, boolean, RegExp | null]>([
    ['a modified file', 'unstaged', 'Modified', true, false, null],
    ['an unstaged deletion', 'unstaged', 'Deleted', true, false, null],
    ['a staged deletion', 'staged', 'Deleted', true, false, /staged deletion/],
    ['a staged rename', 'staged', 'Renamed', true, false, /rename/],
    ['no commits', 'staged', 'Added', false, false, /no commits/],
    ['conflicts left', 'unstaged', 'Modified', true, true, /conflicts/],
  ])('tells whether git can stash: %s', (_, group, type, hasCommits, hasConflicts, reason) => {
    const blocker = stashBlocker([a, item('x', { group, type })], { hasCommits, hasConflicts });
    if (reason === null) {
      expect(blocker).toBeNull();
    } else {
      expect(blocker).toMatch(reason);
    }
  });
});
