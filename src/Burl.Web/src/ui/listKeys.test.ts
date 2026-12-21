import { describe, expect, it } from 'vitest';
import { listMoveTarget } from './listKeys';

const key = (
  name: string,
  modifiers: Partial<{ ctrlKey: boolean; altKey: boolean; metaKey: boolean }> = {},
) => ({
  key: name,
  ctrlKey: false,
  altKey: false,
  metaKey: false,
  ...modifiers,
});

describe('listMoveTarget', () => {
  it('moves by one with the arrows and J/K, by a page and to the ends', () => {
    expect(listMoveTarget(key('ArrowDown'), 3, 50)).toBe(4);
    expect(listMoveTarget(key('j'), 3, 50)).toBe(4);
    expect(listMoveTarget(key('ArrowUp'), 3, 50)).toBe(2);
    expect(listMoveTarget(key('k'), 3, 50)).toBe(2);
    expect(listMoveTarget(key('PageDown'), 3, 50, 20)).toBe(23);
    expect(listMoveTarget(key('PageUp'), 30, 50, 20)).toBe(10);
    expect(listMoveTarget(key('Home'), 30, 50)).toBe(0);
    expect(listMoveTarget(key('End'), 3, 50)).toBe(49);
  });

  it('stays inside the list', () => {
    expect(listMoveTarget(key('ArrowDown'), 49, 50)).toBe(49);
    expect(listMoveTarget(key('k'), 0, 50)).toBe(0);
    expect(listMoveTarget(key('PageUp'), 3, 50)).toBe(0);
    expect(listMoveTarget(key('PageDown'), 45, 50)).toBe(49);
  });

  it('starts at the first row going down and at the last going up when nothing is selected', () => {
    expect(listMoveTarget(key('j'), -1, 5)).toBe(0);
    expect(listMoveTarget(key('ArrowUp'), -1, 5)).toBe(4);
  });

  it('ignores other keys, modified keys and empty lists', () => {
    expect(listMoveTarget(key('x'), 1, 5)).toBeNull();
    expect(listMoveTarget(key('j', { ctrlKey: true }), 1, 5)).toBeNull();
    expect(listMoveTarget(key('ArrowDown', { altKey: true }), 1, 5)).toBeNull();
    expect(listMoveTarget(key('ArrowDown'), -1, 0)).toBeNull();
  });
});
