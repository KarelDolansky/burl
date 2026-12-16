import { useMutation, useQueryClient } from '@tanstack/react-query';
import { useNavigate } from 'react-router';
import { openRepository } from '../api/repositories';
import { queryKeys } from '../api/queryKeys';

/** Opens a repository, refreshes the tabs and recent list, and shows its Changes view. */
export function useOpenRepository() {
  const queryClient = useQueryClient();
  const navigate = useNavigate();
  return useMutation({
    mutationFn: openRepository,
    onSuccess: async (repository) => {
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: queryKeys.repositories }),
        queryClient.invalidateQueries({ queryKey: queryKeys.settings }),
      ]);
      await navigate(`/repo/${repository.id}/changes`);
    },
  });
}
