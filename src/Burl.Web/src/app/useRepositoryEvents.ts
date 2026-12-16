import { useQueryClient } from '@tanstack/react-query';
import { useEffect, useState } from 'react';
import { isStaleAfter, repositoryChangeEvents, repositoryEventsUrl, type WatchFailure } from '../api/events';
import { queryKeys } from '../api/queryKeys';

/**
 * Subscribes to the live updates of a repository and invalidates the queries each change makes stale. After a
 * lost connection, the next `ready` refreshes everything, since changes in between were not reported. When the
 * host cannot watch the repository, the repository is refreshed whenever the window regains focus.
 * Returns the watch failure, if any.
 */
export function useRepositoryEvents(repoId: string): WatchFailure | null {
  const queryClient = useQueryClient();
  const [failure, setFailure] = useState<{ repoId: string; failure: WatchFailure } | null>(null);

  useEffect(() => {
    const source = new EventSource(repositoryEventsUrl(repoId));
    let interrupted = false;
    source.addEventListener('ready', () => {
      if (interrupted) {
        interrupted = false;
        void queryClient.invalidateQueries({ queryKey: queryKeys.repository(repoId) });
      }
    });
    source.addEventListener('error', () => {
      interrupted = true;
    });
    for (const name of repositoryChangeEvents) {
      source.addEventListener(name, () => {
        void queryClient.invalidateQueries({
          predicate: (query) => isStaleAfter(name, repoId, query.queryKey),
        });
      });
    }
    source.addEventListener('watch-failed', (event) => {
      setFailure({ repoId, failure: JSON.parse((event as MessageEvent<string>).data) as WatchFailure });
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
      void queryClient.invalidateQueries({ queryKey: queryKeys.repository(repoId) });
    };
    window.addEventListener('focus', refresh);
    return () => {
      window.removeEventListener('focus', refresh);
    };
  }, [current, repoId, queryClient]);

  return current;
}
