import { useQueryClient } from '@tanstack/react-query';
import { useCallback, useLayoutEffect, useRef } from 'react';
import { useLocation, useNavigate } from 'react-router';
import type { RestoredTabs } from '../api/appState';
import { queryKeys } from '../api/queryKeys';
import { useTabSession } from './useTabSession';

/**
 * Restores tabs with the given request and shows them: remembers their views and groups, reports the skipped ones and
 * opens the active tab, unless the user has left the page `from`, by default the one shown at the call (a server can
 * take long to answer).
 */
export function useRestoreTabs(): (request: () => Promise<RestoredTabs>, from?: string) => Promise<void> {
  const queryClient = useQueryClient();
  const navigate = useNavigate();
  const session = useTabSession();
  const { pathname } = useLocation();
  const shown = useRef(pathname);
  useLayoutEffect(() => {
    shown.current = pathname;
  }, [pathname]);

  return useCallback(
    async (request, from = shown.current) => {
      const restored = await request();
      if (restored.tabs.length === 0 && restored.skipped.length === 0) {
        return;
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
      session.setSkipped(restored.skipped);
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: queryKeys.repositories }),
        queryClient.invalidateQueries({ queryKey: queryKeys.previousTabs }),
      ]);
      const active = restored.activeRepoId;
      if (active !== null && shown.current === from) {
        await navigate(`/repo/${active}/${session.view(active) ?? 'changes'}`);
      }
    },
    [navigate, queryClient, session],
  );
}
