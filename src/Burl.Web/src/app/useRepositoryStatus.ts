import { useQuery } from '@tanstack/react-query';
import { queryKeys } from '../api/queryKeys';
import { fetchStatus } from '../api/repositories';

/** Branch, operation in progress and changes of a repository, from one read that all its views share. */
export function useRepositoryStatus(repoId: string) {
  return useQuery({
    queryKey: queryKeys.status(repoId),
    queryFn: ({ signal }) => fetchStatus(repoId, signal),
  });
}
