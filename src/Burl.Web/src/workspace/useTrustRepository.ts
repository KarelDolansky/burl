import { useMutation, useQueryClient } from '@tanstack/react-query';
import { queryKeys } from '../api/queryKeys';
import { refreshRepository } from '../api/refreshRepository';
import { trustRepository } from '../api/repositories';

/** Trusts a repository; every query of it is refetched, because git now runs with its configured commands. */
export function useTrustRepository(repoId: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: () => trustRepository(repoId),
    onSuccess: async () => {
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: queryKeys.repositories }),
        refreshRepository(queryClient, repoId),
      ]);
    },
  });
}
