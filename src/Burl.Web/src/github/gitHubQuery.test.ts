import { QueryClient, QueryObserver } from '@tanstack/react-query';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import type { PullRequestSummary } from '../api/github';
import { ApiError } from '../api/problem';
import { queryKeys } from '../api/queryKeys';
import {
  gitHubFreshMs,
  gitHubQuery,
  gitHubReturnMs,
  hasRunningChecks,
  refreshGitHubOnReturn,
} from './gitHubQuery';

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
    const after = (data: PullRequestSummary | undefined) => refetchInterval({ state: { data, error: null } });

    expect(after({ ...pullRequest, checks: 'Pending' })).toBe(gitHubFreshMs);
    expect(after({ ...pullRequest, checks: 'Success' })).toBe(false);
    expect(after(undefined)).toBe(false);
  });

  it('is asked for again after a failure that passes on its own', () => {
    const { refetchInterval } = gitHubQuery<PullRequestSummary>(hasRunningChecks);
    const after = (kind: string) =>
      refetchInterval({
        state: {
          data: pullRequest,
          error: new ApiError('read', 502, { type: `https://burl.invalid/${kind}` }),
        },
      });

    expect(after('github-unreachable')).toBe(gitHubFreshMs);
    expect(after('github-rate-limited')).toBe(gitHubFreshMs);
    expect(after('github-not-signed-in')).toBe(false);
  });

  it('is asked for again when the user comes back to the window', async () => {
    const queryClient = new QueryClient();
    const read = vi.fn(() => Promise.resolve([]));
    const readIssue = vi.fn(() => Promise.resolve({}));
    refreshGitHubOnReturn(queryClient, window);
    const stop = [
      new QueryObserver(queryClient, {
        queryKey: queryKeys.gitHubPullRequests('r'),
        queryFn: read,
        ...gitHubQuery(() => false),
      }).subscribe(() => undefined),
      new QueryObserver(queryClient, {
        queryKey: queryKeys.gitHubIssue('r', 7),
        queryFn: readIssue,
      }).subscribe(() => undefined),
    ];
    await vi.advanceTimersByTimeAsync(gitHubReturnMs - 1);

    window.dispatchEvent(new Event('focus'));
    await vi.advanceTimersByTimeAsync(0);
    expect(read).toHaveBeenCalledTimes(1);

    await vi.advanceTimersByTimeAsync(1);
    window.dispatchEvent(new Event('focus'));
    await vi.advanceTimersByTimeAsync(0);
    expect(read).toHaveBeenCalledTimes(2);
    expect(readIssue).toHaveBeenCalledTimes(1);

    stop.forEach((unsubscribe) => {
      unsubscribe();
    });
  });

  it('expects checks of an open pull request shortly after a push', () => {
    const pushed = '2026-03-01T12:59:00Z';

    expect(hasRunningChecks({ ...pullRequest, updatedAt: pushed })).toBe(true);
    expect(hasRunningChecks({ ...pullRequest, updatedAt: pushed, state: 'Merged' })).toBe(false);
    expect(hasRunningChecks(pullRequest)).toBe(false);
  });
});
