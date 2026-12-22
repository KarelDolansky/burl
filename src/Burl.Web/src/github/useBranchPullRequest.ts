import { useQuery } from '@tanstack/react-query';
import { fetchBranchPullRequest } from '../api/github';
import { queryKeys } from '../api/queryKeys';

/**
 * The branch's name on github.com: the upstream's branch when the upstream is on the GitHub remote, else the local
 * name; null without a branch.
 */
export function gitHubBranchName(
  head: string | null,
  upstream: string | null,
  remote: string,
): string | null {
  const prefix = `${remote}/`;
  if (upstream?.startsWith(prefix) === true && upstream.length > prefix.length) {
    return upstream.slice(prefix.length);
  }
  return head;
}

/** The pull request of the current branch on github.com; null when it has none or the data is unavailable. */
export function useBranchPullRequest(repoId: string, branch: string | null) {
  const query = useQuery({
    queryKey: queryKeys.gitHubBranchPullRequest(repoId, branch ?? ''),
    queryFn: () => fetchBranchPullRequest(repoId, branch ?? ''),
    enabled: branch !== null,
    staleTime: 60_000,
    retry: false,
    refetchOnWindowFocus: false,
  });
  return query.data ?? null;
}
