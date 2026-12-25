import { useQueryClient } from '@tanstack/react-query';
import { useCallback, useLayoutEffect, useRef } from 'react';
import { useLocation, useNavigate } from 'react-router';
import type { RestoredTabs } from '../api/appState';
import { queryKeys } from '../api/queryKeys';
import { useTabSession } from './useTabSession';

interface RestoreOptions {
  /** The page that the active tab replaces; another one, where the user went meanwhile, stays. By default the one shown at the call. */
  from?: string;
  /** The tabs restored just before: the last one is shown when the active tab is not restored, and what was skipped stays listed. */
  after?: RestoredTabs;
}

/**
 * Restores tabs with the given request and shows them: remembers their views and groups, reports the skipped ones and
 * opens the active tab.
 */
export function useRestoreTabs(): (
  request: () => Promise<RestoredTabs>,
  options?: RestoreOptions,
) => Promise<RestoredTabs> {
  const queryClient = useQueryClient();
  const navigate = useNavigate();
  const session = useTabSession();
  const { pathname } = useLocation();
  const shown = useRef(pathname);
  useLayoutEffect(() => {
    shown.current = pathname;
  }, [pathname]);

  return useCallback(
    async (request, { from = shown.current, after } = {}) => {
      const restored = await request();
      if (restored.tabs.length === 0 && restored.skipped.length === 0) {
        return restored;
      }

      for (const tab of restored.tabs) {
        if (tab.view !== null) {
          session.setView(tab.repoId, tab.view);
        }
      }
      session.restoreGroups(
        restored.groups,
        restored.tabs.flatMap((tab) =>
          tab.groupId === null ? [] : [{ repoId: tab.repoId, groupId: tab.groupId }],
        ),
      );
      session.setSkipped([...(after === undefined ? [] : session.skipped()), ...restored.skipped]);
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: queryKeys.repositories }),
        queryClient.invalidateQueries({ queryKey: queryKeys.previousTabs }),
      ]);
      const active = restored.activeRepoId ?? after?.tabs.at(-1)?.repoId;
      if (active !== undefined && shown.current === from) {
        await navigate(`/repo/${active}/${session.view(active) ?? 'changes'}`);
      }
      return restored;
    },
    [navigate, queryClient, session],
  );
}
