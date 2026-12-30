import { describe, expect, it } from 'vitest';
import type { RepositoryInfo } from '../api/repositories';
import type { StripItem } from './tabGroups';
import { dropAt, groupOf, join, partsOf, step, type Box, type Movable, type Moved } from './tabOrder';

const width = 100;

/** Reads `a [G b c] (H d) e`: a tab, a group with its tabs, a collapsed group. */
function strip(text: string): StripItem[] {
  return [...text.matchAll(/([[(])(\w+) ([^\])]+)[\])]|(\w+)/g)].map(
    ([, bracket, id = '', members = '', tab]): StripItem =>
      tab === undefined
        ? {
            kind: 'group',
            group: { id, name: id, color: 0, collapsed: bracket === '(' },
            repositories: members.split(' ').map(repository),
          }
        : { kind: 'tab', repository: repository(tab) },
  );
}

function repository(id: string): RepositoryInfo {
  return { id } as RepositoryInfo;
}

function text(moved: Moved | null): string | null {
  return (
    moved?.strip
      .map((item) => {
        if (item.kind === 'tab') {
          return item.repository.id;
        }
        const inner = [item.group.id, ...item.repositories.map(({ id }) => id)].join(' ');
        return item.group.collapsed ? `(${inner})` : `[${inner}]`;
      })
      .join(' ') ?? null
  );
}

/** Drags in a strip whose parts are all 100 wide, so that the left edge is at `position` parts from the start. */
function drop(from: string, movable: Movable, position: number): string | null {
  const items = strip(from);
  const isMoving = (part: string) =>
    movable.kind === 'tab'
      ? part === `tab:${movable.id}`
      : partsOf(items.filter((item) => item.kind === 'group' && item.group.id === movable.id)).includes(part);
  const others = partsOf(items).filter((part) => !isMoving(part));
  const boxes = new Map(others.map((part, index): [string, Box] => [part, { left: index * width, width }]));
  const count = partsOf(items).filter(isMoving).length;
  return text(dropAt(items, movable, { left: position * width, width: count * width }, boxes));
}

const tab = (id: string): Movable => ({ kind: 'tab', id });
const group = (id: string): Movable => ({ kind: 'group', id });

describe('partsOf', () => {
  it('shows the label of a collapsed group without its tabs', () => {
    expect(partsOf(strip('a [G b c] (H d) e'))).toEqual([
      'tab:a',
      'group:G',
      'tab:b',
      'tab:c',
      'group:H',
      'tab:e',
    ]);
  });
});

describe('dropAt', () => {
  it.each([
    ['a', -1, 'a b c'],
    ['a', 0.4, 'a b c'],
    ['a', 0.6, 'b a c'],
    ['a', 1.6, 'b c a'],
    ['a', 9, 'b c a'],
    ['c', 1.4, 'a c b'],
    ['c', 0, 'c a b'],
  ])('puts tab %s at %s', (id, position, expected) => {
    expect(drop('a b c', tab(id), position)).toBe(expected);
  });

  it.each([
    ['in front of the group', 'a', 0.4, 'a [G b c] d'],
    ['as its first tab', 'a', 0.6, '[G a b c] d'],
    ['between its tabs', 'a', 1.6, '[G b a c] d'],
    ['as its last tab', 'a', 2.6, '[G b c a] d'],
    ['behind it', 'a', 2.8, '[G b c] a d'],
    ['at the end of its own group', 'b', 3.4, 'a [G c b] d'],
    ['out of its group to the right', 'c', 3.6, 'a [G b] d c'],
    ['out of its group to the left', 'b', 1.4, 'a b [G c] d'],
    ['in its place', 'd', 4, 'a [G b c] d'],
    ['on a part of the last tab of the group', 'd', 3.7, 'a [G b c d]'],
  ])('puts a tab %s', (_, id, position, expected) => {
    expect(drop('a [G b c] d', tab(id), position)).toBe(expected);
  });

  it('takes a tab out of a group at the end of the strip', () => {
    expect(drop('a [G b c]', tab('c'), 3.4)).toBe('a [G b c]');
    expect(drop('a [G b c]', tab('c'), 3.6)).toBe('a [G b] c');
  });

  it('drops a group without its only tab', () => {
    expect(drop('a [G b] c', tab('b'), 2)).toBe('a [G b] c');
    expect(drop('a [G b] c', tab('b'), 2.7)).toBe('a c b');
    expect(drop('a [G b] c', tab('b'), 0)).toBe('b a c');
  });

  it('passes a collapsed group', () => {
    expect(drop('a (G b c) d', tab('a'), 0.6)).toBe('(G b c) a d');
    expect(drop('a (G b c) d', tab('d'), 1.4)).toBe('a d (G b c)');
  });

  it('moves a group with its tabs and never into another one', () => {
    expect(drop('a [G b c] [H d e] f', group('G'), 0.4)).toBe('[G b c] a [H d e] f');
    expect(drop('a [G b c] [H d e] f', group('G'), 2.4)).toBe('a [G b c] [H d e] f');
    expect(drop('a [G b c] [H d e] f', group('G'), 2.6)).toBe('a [H d e] [G b c] f');
    expect(drop('a [G b c] [H d e] f', group('H'), 9)).toBe('a [G b c] f [H d e]');
  });

  it('does nothing for a tab that is gone', () => {
    expect(drop('a b', tab('c'), 0)).toBeNull();
    expect(drop('a b', group('G'), 0)).toBeNull();
  });
});

describe('step', () => {
  const walk = (from: string, movable: Movable, offset: 1 | -1) => {
    const seen: string[] = [];
    let current: StripItem[] | undefined = strip(from);
    while (current !== undefined) {
      const moved: Moved | null = step(current, movable, offset);
      current = moved?.strip;
      if (moved !== null) {
        seen.push(text(moved) ?? '');
      }
    }
    return seen;
  };

  it('takes a tab through a group and back', () => {
    expect(walk('a [G b c] d', tab('a'), 1)).toEqual([
      '[G a b c] d',
      '[G b a c] d',
      '[G b c a] d',
      '[G b c] a d',
      '[G b c] d a',
    ]);
    expect(walk('[G b c] d a', tab('a'), -1)).toEqual([
      '[G b c] a d',
      '[G b c a] d',
      '[G b a c] d',
      '[G a b c] d',
      'a [G b c] d',
    ]);
  });

  it('passes a collapsed group, and takes a tab out of one', () => {
    expect(walk('a (G b c) d', tab('a'), 1)).toEqual(['(G b c) a d', '(G b c) d a']);
    expect(text(step(strip('a (G b c) d'), tab('b'), 1))).toBe('a (G c) b d');
    expect(text(step(strip('a (G b c) d'), tab('b'), -1))).toBe('a b (G c) d');
  });

  it('moves a group past tabs and other groups', () => {
    expect(walk('[G b c] a (H d)', group('G'), 1)).toEqual(['a [G b c] (H d)', 'a (H d) [G b c]']);
    expect(walk('[G b c] a (H d)', group('G'), -1)).toEqual([]);
  });

  it('does nothing for what is not there', () => {
    expect(step(strip('a'), tab('b'), 1)).toBeNull();
    expect(step(strip('a'), group('G'), 1)).toBeNull();
  });
});

describe('join', () => {
  it('puts a tab at the end of a group, which stays where it is', () => {
    expect(text(join(strip('a [G b c] d'), 'a', 'G'))).toBe('[G b c a] d');
    expect(text(join(strip('a (G b) [H c]'), 'c', 'G'))).toBe('a (G b c)');
    expect(join(strip('a [G b]'), 'a', 'H')).toBeNull();
  });
});

describe('groupOf', () => {
  it('finds the group of a tab', () => {
    expect(groupOf(strip('a (G b)'), 'b')).toBe('G');
    expect(groupOf(strip('a (G b)'), 'a')).toBeUndefined();
  });
});
