import { useMutation, useQueryClient } from '@tanstack/react-query';
import { useNavigate } from 'react-router';
import { openRepository } from '../api/repositories';
import { queryKeys } from '../api/queryKeys';
import { isTabView } from '../tabs/tabSession';
import { useTabSession } from '../tabs/useTabSession';
import { useShownPath } from './useShownPath';

export interface OpenRequest {
  path: string;
  /** The view to show (`history?ref=main`); the Changes view when absent. */
  view?: string | undefined;
  /** Replace the current history entry, which only passed the request on. */
  replace?: boolean;
}

/**
 * Opens a repository, refreshes the tabs and recent list, and shows the requested view. When the user went to another
 * page meanwhile, the repository is only a new tab, which keeps that view, and a failure is shown above that page.
 */
export function useOpenRepository() {
  const queryClient = useQueryClient();
  const navigate = useNavigate();
  const session = useTabSession();
  const shown = useShownPath();
  return useMutation({
    mutationFn: ({ path }: OpenRequest) => openRepository(path),
    onMutate: () => ({ from: shown.current }),
    onSuccess: async (repository, { view, replace = false }, { from }) => {
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: queryKeys.repositories }),
        queryClient.invalidateQueries({ queryKey: queryKeys.settings }),
      ]);
      const requested = view !== undefined && isTabView(view) ? view : null;
      if (shown.current === from) {
        await navigate(`/repo/${repository.id}/${requested ?? 'changes'}`, { replace });
      } else if (requested !== null && session.view(repository.id) === undefined) {
        session.setView(repository.id, requested);
      }
    },
    onError: (error, _request, context) => {
      if (shown.current !== context?.from) {
        session.addOpenFailure(error);
      }
    },
  });
}
