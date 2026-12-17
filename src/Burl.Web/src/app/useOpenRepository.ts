import { useMutation, useQueryClient } from '@tanstack/react-query';
import { useNavigate } from 'react-router';
import { openRepository } from '../api/repositories';
import { queryKeys } from '../api/queryKeys';
import { isTabView } from '../tabs/tabSession';

export interface OpenRequest {
  path: string;
  /** The view to show (`history?ref=main`); the Changes view when absent. */
  view?: string | undefined;
  /** Replace the current history entry, which only passed the request on. */
  replace?: boolean;
}

/** Opens a repository, refreshes the tabs and recent list, and shows the requested view. */
export function useOpenRepository() {
  const queryClient = useQueryClient();
  const navigate = useNavigate();
  return useMutation({
    mutationFn: ({ path }: OpenRequest) => openRepository(path),
    onSuccess: async (repository, { view, replace = false }) => {
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: queryKeys.repositories }),
        queryClient.invalidateQueries({ queryKey: queryKeys.settings }),
      ]);
      await navigate(`/repo/${repository.id}/${view !== undefined && isTabView(view) ? view : 'changes'}`, {
        replace,
      });
    },
  });
}
