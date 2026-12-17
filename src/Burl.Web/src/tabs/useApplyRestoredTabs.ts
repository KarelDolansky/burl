import { useQueryClient } from '@tanstack/react-query';
import { useCallback } from 'react';
import { useNavigate } from 'react-router';
import type { RestoredTabs } from '../api/appState';
import { queryKeys } from '../api/queryKeys';
import { useTabSession } from './useTabSession';

/** Shows restored tabs: remembers their views and groups, reports the skipped ones and opens the active tab. */
export function useApplyRestoredTabs(): (restored: RestoredTabs) => Promise<void> {
  const queryClient = useQueryClient();
  const navigate = useNavigate();
  const session = useTabSession();
  return useCallback(
    async (restored: RestoredTabs) => {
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
      if (active !== null) {
        await navigate(`/repo/${active}/${session.view(active) ?? 'changes'}`);
      }
    },
    [navigate, queryClient, session],
  );
}
