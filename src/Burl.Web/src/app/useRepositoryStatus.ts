import { useQuery } from '@tanstack/react-query';
import { queryKeys } from '../api/queryKeys';
import { fetchStatus } from '../api/repositories';

/**
 * Branch, operation in progress and changes of a repository, from one read that all its views share. It also depends on
 * the user's own ignore rules, which are outside the repository and not watched, so it is read whenever the window
 * is shown again.
 */
export function useRepositoryStatus(repoId: string) {
  return useQuery({
    queryKey: queryKeys.status(repoId),
    queryFn: ({ signal }) => fetchStatus(repoId, signal),
    refetchOnWindowFocus: 'always',
  });
}
