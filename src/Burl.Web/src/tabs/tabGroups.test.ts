import { describe, expect, it } from 'vitest';
import type { RepositoryInfo } from '../api/repositories';
import {
  emptyLayout,
  nextGroupColor,
  stripRepositories,
  tabStrip,
  type TabGroup,
  type TabLayout,
} from './tabGroups';

function repository(id: string): RepositoryInfo {
  return {
    id,
    workingTree: `/home/alice/projects/${id}`,
    gitDirectory: `/home/alice/projects/${id}/.git`,
    location: `/home/alice/projects/${id}`,
    remote: null,
    isBare: false,
    isPartialClone: false,
    keepsReflog: true,
    trust: {
      isTrusted: false,
      isRestricted: false,
      commandSettings: [],
      allowsWrites: true,
      writeCommandSettings: [],
    },
  };
}

function group(id: string, color = 0): TabGroup {
  return { id, name: id, color, collapsed: false };
}

describe('tabStrip', () => {
  it('keeps the open order without groups', () => {
    const strip = tabStrip([repository('a'), repository('b')], emptyLayout);

    expect(strip.map((item) => item.kind)).toEqual(['tab', 'tab']);
  });

  it('puts the tabs of a group together where its first tab is', () => {
    const layout: TabLayout = {
      groups: new Map([['g1', group('g1')]]),
      membership: new Map([
        ['b', 'g1'],
        ['d', 'g1'],
      ]),
    };

    const strip = tabStrip(['a', 'b', 'c', 'd'].map(repository), layout);

    expect(strip.map((item) => (item.kind === 'tab' ? item.repository.id : item.group.id))).toEqual([
      'a',
      'g1',
      'c',
    ]);
    expect(stripRepositories(strip).map((item) => item.id)).toEqual(['a', 'b', 'd', 'c']);
  });

  it('shows a tab whose group is unknown on its own', () => {
    const layout: TabLayout = { groups: new Map(), membership: new Map([['a', 'gone']]) };

    expect(tabStrip([repository('a')], layout)).toEqual([{ kind: 'tab', repository: repository('a') }]);
  });
});

describe('nextGroupColor', () => {
  it('takes the first colour no group uses', () => {
    const groups = new Map([
      ['g1', group('g1', 0)],
      ['g2', group('g2', 2)],
    ]);

    expect(nextGroupColor(groups)).toBe(1);
  });

  it('cycles when every colour is used', () => {
    const groups = new Map(
      Array.from({ length: 9 }, (_, index) => [`g${String(index)}`, group('g', index % 8)]),
    );

    expect(nextGroupColor(groups)).toBe(1);
  });
});
