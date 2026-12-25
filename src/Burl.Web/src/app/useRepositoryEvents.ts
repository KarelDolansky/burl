import { useQueryClient } from '@tanstack/react-query';
import { useEffect, useState } from 'react';
import {
  isStaleAfter,
  repositoryChangeEvents,
  repositoryEventsUrl,
  type RepositoryEventInfo,
  type WatchFailure,
} from '../api/events';
import { queryKeys } from '../api/queryKeys';
import { refreshRepository } from '../api/refreshRepository';
import { setUnreportedChanges } from '../api/unreportedChanges';

/**
 * Subscribes to the live updates of a repository and invalidates the queries each change makes stale; an answer asked
 * for after the change stays. Changes before `ready` are not reported, neither the first time nor after a lost
 * connection, so it refreshes everything that was read before, also what the list of open repositories says about it
 * (its trust). So does `repository-reopened`: its config changed or another
 * repository took its place, and the host watches it anew. When the host cannot watch the repository, which it says after
 * either of the two, the repository is refreshed whenever the window regains focus.
 * Returns the watch failure, if any.
 */
export function useRepositoryEvents(repoId: string): WatchFailure | null {
  const queryClient = useQueryClient();
  const [failure, setFailure] = useState<{ repoId: string; failure: WatchFailure } | null>(null);

  useEffect(() => {
    const source = new EventSource(repositoryEventsUrl(repoId));
    const on = (name: string, handle: (changedAt: number, failure: WatchFailure | null) => void) => {
      source.addEventListener(name, (event) => {
        const info = JSON.parse((event as MessageEvent<string>).data) as RepositoryEventInfo;
        setUnreportedChanges(queryClient, repoId, !info.reportsEveryChange);
        handle(performance.now() - info.changedMsAgo, info.failure);
      });
    };
    on('ready', (changedAt) => {
      setFailure(null);
      void queryClient.invalidateQueries({ queryKey: queryKeys.repositories });
      void refreshRepository(queryClient, repoId, { changedAt, running: 'finish' });
    });
    on('repository-reopened', (changedAt) => {
      setFailure(null);
      void queryClient.invalidateQueries({ queryKey: queryKeys.repositories });
      void refreshRepository(queryClient, repoId, { changedAt, running: 'finish' });
    });
    for (const name of repositoryChangeEvents) {
      on(name, (changedAt) => {
        void refreshRepository(queryClient, repoId, {
          changedAt,
          running: 'finish',
          isStale: (queryKey) => isStaleAfter(name, repoId, queryKey),
        });
      });
    }
    on('watch-failed', (_, reason) => {
      if (reason !== null) {
        setFailure({ repoId, failure: reason });
      }
    });
    source.addEventListener('error', () => {
      setUnreportedChanges(queryClient, repoId, true);
    });
    return () => {
      source.close();
    };
  }, [repoId, queryClient]);

  const current = failure?.repoId === repoId ? failure.failure : null;

  useEffect(() => {
    if (current === null) {
      return;
    }
    const refresh = () => {
      void refreshRepository(queryClient, repoId);
    };
    window.addEventListener('focus', refresh);
    return () => {
      window.removeEventListener('focus', refresh);
    };
  }, [current, repoId, queryClient]);

  return current;
}
