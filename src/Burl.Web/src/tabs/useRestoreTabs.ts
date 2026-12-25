import { useQueryClient } from '@tanstack/react-query';
import { useCallback, useLayoutEffect, useRef } from 'react';
import { useLocation, useNavigate } from 'react-router';
import type { RestoredTabs } from '../api/appState';
import { queryKeys } from '../api/queryKeys';
import { useTabSession } from './useTabSession';

interface RestoreOptions {
  /** The page that the active tab replaces; another one, where the user went meanwhile, stays. By default the one shown at the call. */
  from?: string;
  /**
   * The tabs restored just before: the last one is shown when the active tab is not restored, and those skipped then
   * for good stay listed.
   */
  after?: RestoredTabs;
}

/**
 * Restores tabs with the given request and shows them: remembers their views and groups, reports the skipped ones and
 * opens the active tab. A tab the user already opened meanwhile keeps its view and its group.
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
      session.setRestoring(true);
      try {
        const restored = await request();
        if (restored.tabs.length === 0 && restored.skipped.length === 0) {
          return restored;
        }

        const added = restored.tabs.filter((tab) => session.view(tab.repoId) === undefined);
        for (const tab of added) {
          if (tab.view !== null) {
            session.setView(tab.repoId, tab.view);
          }
        }
        session.restoreGroups(
          restored.groups,
          added.flatMap((tab) =>
            tab.groupId === null ? [] : [{ repoId: tab.repoId, groupId: tab.groupId }],
          ),
        );
        const listed = after === undefined ? [] : session.skipped().filter((tab) => !tab.canRetry);
        session.setSkipped([...listed, ...restored.skipped]);
        await Promise.all([
          queryClient.invalidateQueries({ queryKey: queryKeys.repositories }),
          queryClient.invalidateQueries({ queryKey: queryKeys.previousTabs }),
        ]);
        const active = restored.activeRepoId ?? after?.tabs.at(-1)?.repoId;
        if (active !== undefined && shown.current === from) {
          await navigate(`/repo/${active}/${session.view(active) ?? 'changes'}`);
        }
        return restored;
      } finally {
        session.setRestoring(false);
      }
    },
    [navigate, queryClient, session],
  );
}
