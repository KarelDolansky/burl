import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import type { PullRequestSummary } from '../api/github';
import { gitHubFreshMs, gitHubQuery, hasRunningChecks } from './gitHubQuery';

const pullRequest: PullRequestSummary = {
  number: 7,
  title: 'Change 7',
  state: 'Open',
  isDraft: false,
  author: 'bob-example',
  headBranch: 'topic-7',
  headCommit: 'a'.repeat(40),
  baseBranch: 'main',
  baseCommit: 'b'.repeat(40),
  fromFork: false,
  updatedAt: '2026-03-01T12:00:00Z',
  reviewDecision: null,
  checks: null,
  url: 'https://github.com/example-org/app/pull/7',
  comparable: true,
};

describe('data from github.com', () => {
  beforeEach(() => {
    vi.useFakeTimers({ now: Date.parse('2026-03-01T13:00:00Z') });
  });

  afterEach(() => {
    vi.useRealTimers();
  });

  it('is asked for again while checks run', () => {
    const { refetchInterval } = gitHubQuery<PullRequestSummary>(hasRunningChecks);
    const after = (data: PullRequestSummary | undefined) => refetchInterval({ state: { data } });

    expect(after({ ...pullRequest, checks: 'Pending' })).toBe(gitHubFreshMs);
    expect(after({ ...pullRequest, checks: 'Success' })).toBe(false);
    expect(after(undefined)).toBe(false);
  });

  it('expects checks of an open pull request shortly after a push', () => {
    const pushed = '2026-03-01T12:59:00Z';

    expect(hasRunningChecks({ ...pullRequest, updatedAt: pushed })).toBe(true);
    expect(hasRunningChecks({ ...pullRequest, updatedAt: pushed, state: 'Merged' })).toBe(false);
    expect(hasRunningChecks(pullRequest)).toBe(false);
  });
});
