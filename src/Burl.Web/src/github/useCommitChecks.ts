import { useQueries, type UseQueryResult } from '@tanstack/react-query';
import { fetchCommitChecks, type CommitChecks } from '../api/github';
import { queryKeys } from '../api/queryKeys';

/** Commits asked about in one request: the most the API takes. */
export const checksChunkSize = 50;

/** Checks change while runs finish; asked again after this long. */
const checksStaleMs = 60_000;

/** The chunks of `count` commits, by index, that the rows `first`…`last` fall in. */
export function visibleChunks(first: number, last: number, count: number): number[] {
  if (count === 0 || last < first) {
    return [];
  }
  const from = Math.floor(Math.max(0, first) / checksChunkSize);
  const to = Math.floor(Math.min(count - 1, last) / checksChunkSize);
  return Array.from({ length: to - from + 1 }, (_, index) => from + index);
}

/**
 * The checks on github.com of the commits around the visible rows, by commit id. Empty while the repository is not
 * on GitHub, Burl is not signed in or the rate limit is reached: the list then simply shows no checks.
 */
export function useCommitChecks(
  repoId: string,
  onGitHub: boolean,
  commits: readonly { id: string }[],
  visible: { first: number; last: number },
): ReadonlyMap<string, CommitChecks> {
  const chunks = onGitHub ? visibleChunks(visible.first, visible.last, commits.length) : [];
  return useQueries({
    queries: chunks.map((chunk) => {
      const ids = commits
        .slice(chunk * checksChunkSize, (chunk + 1) * checksChunkSize)
        .map((commit) => commit.id);
      return {
        queryKey: queryKeys.gitHubChecks(repoId, ids),
        queryFn: () => fetchCommitChecks(repoId, ids),
        staleTime: checksStaleMs,
        retry: false,
        refetchOnWindowFocus: false,
      };
    }),
    combine: checksById,
  });
}

function checksById(results: UseQueryResult<CommitChecks[]>[]): ReadonlyMap<string, CommitChecks> {
  return new Map(results.flatMap((result) => result.data ?? []).map((checks) => [checks.commit, checks]));
}
