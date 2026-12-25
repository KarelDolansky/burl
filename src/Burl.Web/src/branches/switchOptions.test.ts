import { describe, expect, it } from 'vitest';
import type { GitRef } from '../api/history';
import { switchSections, type SwitchOption } from './switchOptions';

function gitRef(kind: GitRef['kind'], name: string, day: number, extra: Partial<GitRef> = {}): GitRef {
  const space = { Branch: 'heads', RemoteBranch: 'remotes', Tag: 'tags' }[kind];
  return {
    kind,
    name,
    fullName: `refs/${space}/${name}`,
    commit: 'a'.repeat(40),
    isHead: false,
    upstream: null,
    tip: {
      subject: 'Subject',
      authorName: 'Alice Example',
      committedAt: `2026-03-0${String(day)}T12:00:00Z`,
    },
    ...extra,
  };
}

function names(options: readonly SwitchOption[] | undefined): string[] | undefined {
  return options?.map((option) => (option.kind === 'create' ? option.name : option.ref.name));
}

function shown(refs: readonly GitRef[], filter = ''): Record<string, string[] | undefined> {
  return Object.fromEntries(
    switchSections(refs, filter).map((section) => [section.title, names(section.options)]),
  );
}

describe('switchSections', () => {
  it('lists the other branches with the newest commit first', () => {
    const refs = [
      gitRef('Branch', 'main', 5, { isHead: true }),
      gitRef('Branch', 'old', 1),
      gitRef('Branch', 'new', 4),
      gitRef('Tag', 'v1.0', 4),
    ];

    expect(shown(refs)).toEqual({ Branches: ['new', 'old'], 'New branch': [''] });
  });

  it('offers the remote branches that have no local branch', () => {
    const refs = [
      gitRef('Branch', 'main', 5, { isHead: true, upstream: 'origin/main' }),
      gitRef('Branch', 'mine', 3, { upstream: 'origin/theirs' }),
      gitRef('RemoteBranch', 'origin/main', 5),
      gitRef('RemoteBranch', 'origin/theirs', 3),
      gitRef('RemoteBranch', 'origin/feature/search', 2),
    ];

    const remote = switchSections(refs, '').find((section) => section.title === 'Remote branches');
    expect(remote?.options).toEqual([{ kind: 'remote', ref: refs[4], name: 'feature/search' }]);
  });

  it('finds branches by any part of the name and names a new branch by the text', () => {
    const refs = [gitRef('Branch', 'feature/Search', 1), gitRef('Branch', 'main', 2, { isHead: true })];

    expect(shown(refs, ' search ')).toEqual({ Branches: ['feature/Search'], 'New branch': ['search'] });
  });

  it('lists at most 100 branches of a section and counts the rest', () => {
    const refs = Array.from({ length: 130 }, (_, index) =>
      gitRef('RemoteBranch', `origin/${String(index)}`, 1),
    );

    const remote = switchSections(refs, '').find((section) => section.title === 'Remote branches');
    expect(remote?.options).toHaveLength(100);
    expect(remote?.hidden).toBe(30);
  });

  it('offers no new branch under a name that exists', () => {
    expect(shown([gitRef('Branch', 'main', 2, { isHead: true })], 'main')).toEqual({});
  });
});
