import { useMutation, useQuery } from '@tanstack/react-query';
import { useEffect } from 'react';
import { useLocation, useMatch } from 'react-router';
import { saveTabs, type TabEntry } from '../api/appState';
import { queryKeys } from '../api/queryKeys';
import { listRepositories } from '../api/repositories';
import { tabViewOf } from './tabSession';
import { useStartupSettled, useTabSession, useTabViews } from './useTabSession';

const saveDelayMs = 300;

/**
 * Remembers the view of the active repository tab and saves the open tabs, in order and with their views, for the
 * next start. Saving begins once the start of the window has settled, so the last session stays until then. A
 * failed save is tried again with the next change.
 */
export function useTabPersistence(): void {
  const session = useTabSession();
  const location = useLocation();
  const active = useMatch('/repo/:repoId/*')?.params.repoId ?? null;
  const repositories = useQuery({ queryKey: queryKeys.repositories, queryFn: listRepositories });
  const views = useTabViews();
  const settled = useStartupSettled();
  const { mutate: save } = useMutation({
    mutationFn: ({ tabs, activeRepoId }: { tabs: TabEntry[]; activeRepoId: string | null }) =>
      saveTabs(tabs, activeRepoId),
  });

  useEffect(() => {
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
        tabs: open.map((repository) => ({ repoId: repository.id, view: views.get(repository.id) ?? null })),
        activeRepoId: active,
      });
    }, saveDelayMs);
    return () => {
      clearTimeout(timer);
    };
  }, [settled, open, views, active, save]);
}
