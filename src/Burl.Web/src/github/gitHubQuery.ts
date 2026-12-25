import type { QueryClient } from '@tanstack/react-query';
import type { PullRequestSummary } from '../api/github';
import { ApiError } from '../api/problem';
import { queryKeys } from '../api/queryKeys';

/** How long an answer from github.com counts as current, and how often it is asked for again while checks run. */
export const gitHubFreshMs = 60_000;

/** The same when the user comes back to the window: often from github.com, where they merged or reviewed. */
export const gitHubReturnMs = 10_000;

/** GitHub starts the checks of pushed commits some seconds after the push. */
const checksStartMs = 5 * 60_000;

/** Failures that pass on their own: no connection to github.com, and a rate limit until its reset. */
function isPassing(error: Error | null): boolean {
  return (
    error instanceof ApiError && (error.kind === 'github-unreachable' || error.kind === 'github-rate-limited')
  );
}

/**
 * Options of a query for data from github.com, which announces no changes: it is asked again when the view or the
 * window is shown again, and every minute while `isRunning` says that checks of the data have not finished, or after a
 * failure that passes on its own.
 */
export function gitHubQuery<T>(isRunning: (data: T) => boolean) {
  return {
    staleTime: gitHubFreshMs,
    retry: false,
    refetchInterval: ({ state }: { state: { data: T | undefined; error: Error | null } }) =>
      isPassing(state.error) || (state.data !== undefined && isRunning(state.data)) ? gitHubFreshMs : false,
  } as const;
}

/** Asks again for the pull requests and checks that are shown when the user comes back to the window. */
export function refreshGitHubOnReturn(queryClient: QueryClient, target: Window): void {
  target.addEventListener('focus', () => {
    void queryClient.refetchQueries(
      {
        queryKey: queryKeys.allGitHubData,
        type: 'active',
        predicate: ({ queryKey, state }) =>
          queryKey[2] !== 'issue' &&
          Date.now() - Math.max(state.dataUpdatedAt, state.errorUpdatedAt) >= gitHubReturnMs,
      },
      { cancelRefetch: false },
    );
  });
}

/** Whether checks of a pull request have not finished, or may still start after a push. */
export function hasRunningChecks(pullRequest: PullRequestSummary): boolean {
  return (
    pullRequest.checks === 'Pending' ||
    (pullRequest.checks === null &&
      pullRequest.state === 'Open' &&
      Date.now() - Date.parse(pullRequest.updatedAt) < checksStartMs)
  );
}
