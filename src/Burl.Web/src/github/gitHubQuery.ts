import type { PullRequestSummary } from '../api/github';

/** How long an answer from github.com counts as current, and how often it is asked for again while checks run. */
export const gitHubFreshMs = 60_000;

/** GitHub starts the checks of pushed commits some seconds after the push. */
const checksStartMs = 5 * 60_000;

/**
 * Options of a query for data from github.com, which announces no changes: it is asked again when the view or the
 * window is shown again, and every minute while `isRunning` says that checks of the data have not finished.
 */
export function gitHubQuery<T>(isRunning: (data: T) => boolean) {
  return {
    staleTime: gitHubFreshMs,
    retry: false,
    refetchInterval: (query: { state: { data: T | undefined } }) =>
      query.state.data !== undefined && isRunning(query.state.data) ? gitHubFreshMs : false,
  } as const;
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
