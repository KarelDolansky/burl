import { useQuery } from '@tanstack/react-query';
import { queryKeys } from '../api/queryKeys';
import { listRepositories } from '../api/repositories';

/** Whether git notes where HEAD and the branches of the repository were, so that Burl finds commits that left them. */
export function useKeepsReflog(repoId: string): boolean {
  const repositories = useQuery({ queryKey: queryKeys.repositories, queryFn: listRepositories });
  return repositories.data?.find((repository) => repository.id === repoId)?.keepsReflog !== false;
}
