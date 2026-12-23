import { useQueryClient } from '@tanstack/react-query';
import { useEffect, useState } from 'react';
import { isStaleAfter, repositoryChangeEvents, repositoryEventsUrl, type WatchFailure } from '../api/events';
import { refreshRepository } from '../api/refreshRepository';

/**
 * Subscribes to the live updates of a repository and invalidates the queries each change makes stale. Changes before
 * `ready` are not reported, neither the first time nor after a lost connection, so it refreshes everything. When the
 * host cannot watch the repository, the repository is refreshed whenever the window regains focus.
 * Returns the watch failure, if any.
 */
export function useRepositoryEvents(repoId: string): WatchFailure | null {
  const queryClient = useQueryClient();
  const [failure, setFailure] = useState<{ repoId: string; failure: WatchFailure } | null>(null);

  useEffect(() => {
    const source = new EventSource(repositoryEventsUrl(repoId));
    source.addEventListener('ready', () => {
      void refreshRepository(queryClient, repoId);
    });
    for (const name of repositoryChangeEvents) {
      source.addEventListener(name, () => {
        void refreshRepository(
          queryClient,
          repoId,
          (queryKey) => isStaleAfter(name, repoId, queryKey),
          'finish',
        );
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
      void refreshRepository(queryClient, repoId);
    };
    window.addEventListener('focus', refresh);
    return () => {
      window.removeEventListener('focus', refresh);
    };
  }, [current, repoId, queryClient]);

  return current;
}
