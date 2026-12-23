import { describe, expect, it } from 'vitest';
import type { GitRef } from '../api/history';
import type { RepositorySummary } from '../api/repositories';
import { changesText, recentBranches, upstreamText } from './overviewData';

function ref(name: string, committedAt: string, kind: GitRef['kind'] = 'Branch'): GitRef {
  return {
    kind,
    name,
    fullName: `refs/${kind}/${name}`,
    commit: 'a'.repeat(40),
    isHead: false,
    tip: { subject: 'Example', authorName: 'Alice Example', committedAt },
  };
}

const branch: RepositorySummary['branch'] = {
  commit: 'a'.repeat(40),
  head: 'main',
  upstream: 'origin/main',
  ahead: 0,
  behind: 0,
};

describe('recentBranches', () => {
  it('lists the local branches with the newest commits first, across time zones', () => {
    const refs = [
      ref('old', '2026-01-01T09:00:00Z'),
      ref('newest', '2026-01-05T08:00:00-05:00'),
      ref('second', '2026-01-05T12:30:00Z'),
      ref('origin/main', '2026-02-01T09:00:00Z', 'RemoteBranch'),
      ref('v1.0', '2026-02-01T09:00:00Z', 'Tag'),
    ];

    expect(recentBranches(refs, 2).map((candidate) => candidate.name)).toEqual(['newest', 'second']);
  });
});

describe('upstreamText', () => {
  it.each<[Partial<RepositorySummary['branch']>, string | null]>([
    [{}, 'Up to date with origin/main.'],
    [{ ahead: 1 }, '1 commit to push (origin/main).'],
    [{ ahead: 2, behind: 1 }, '2 commits to push and 1 commit to pull (origin/main).'],
    [{ ahead: null, behind: null }, 'The upstream origin/main no longer exists.'],
    [{ upstream: null, ahead: null, behind: null }, 'The branch has no upstream yet.'],
    [{ head: null, upstream: null }, 'No branch is checked out.'],
    [{ commit: null }, null],
  ])('describes %o', (change, expected) => {
    expect(upstreamText({ ...branch, ...change })).toBe(expected);
  });
});

describe('changesText', () => {
  it('names only the kinds of changes there are', () => {
    expect(changesText({ staged: 2, unstaged: 0, untracked: 1, conflicted: 0 })).toBe(
      '2 staged, 1 untracked',
    );
    expect(changesText({ staged: 0, unstaged: 0, untracked: 0, conflicted: 0 })).toBe('No changes');
  });
});
