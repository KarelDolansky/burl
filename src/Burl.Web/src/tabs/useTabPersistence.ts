import { useMutation, useQuery } from '@tanstack/react-query';
import { useEffect, useLayoutEffect } from 'react';
import { useLocation, useMatch } from 'react-router';
import { saveTabs, type TabEntry, type TabGroupEntry } from '../api/appState';
import { queryKeys } from '../api/queryKeys';
import { listRepositories } from '../api/repositories';
import { stripRepositories, tabStrip } from './tabGroups';
import { savedTabView, tabViewOf } from './tabSession';
import { useStartupSettled, useTabLayout, useTabSession, useTabViews } from './useTabSession';

const saveDelayMs = 300;

/**
 * Remembers the view of the active repository tab when React commits it, so a tab closed or left right after a
 * navigation keeps the view it shows, and saves the open tabs, in order and with their views and groups, for the
 * next start. Saving begins once the start of the window has settled, so the last session stays until then. A
 * failed save is tried again with the next change.
 */
export function useTabPersistence(): void {
  const session = useTabSession();
  const location = useLocation();
  const active = useMatch('/repo/:repoId/*')?.params.repoId ?? null;
  const repositories = useQuery({ queryKey: queryKeys.repositories, queryFn: listRepositories });
  const views = useTabViews();
  const layout = useTabLayout();
  const settled = useStartupSettled();
  const { mutate: save } = useMutation({
    mutationFn: ({
      tabs,
      activeRepoId,
      groups,
    }: {
      tabs: TabEntry[];
      activeRepoId: string | null;
      groups: TabGroupEntry[];
    }) => saveTabs(tabs, activeRepoId, groups),
  });

  useLayoutEffect(() => {
    if (active !== null) {
      const view = tabViewOf(active, location.pathname, location.search);
      if (view !== null) {
        session.setView(active, view);
      }
    }
  }, [active, location.pathname, location.search, session]);

  const open = repositories.data;
  useEffect(() => {
    if (!settled || open === undefined) {
      return;
    }
    const timer = setTimeout(() => {
      save({
        tabs: stripRepositories(tabStrip(open, layout)).map((repository) => ({
          repoId: repository.id,
          view: savedTabView(views.get(repository.id)),
          groupId: layout.membership.get(repository.id) ?? null,
        })),
        activeRepoId: active,
        groups: [...layout.groups.values()],
      });
    }, saveDelayMs);
    return () => {
      clearTimeout(timer);
    };
  }, [settled, open, views, layout, active, save]);
}
