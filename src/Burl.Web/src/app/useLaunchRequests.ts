import { useQueryClient } from '@tanstack/react-query';
import { useEffect, useRef, useState } from 'react';
import { useNavigate } from 'react-router';
import { subscribeAppEvent, takeLaunchRequests } from '../api/appInfo';
import { ApiError } from '../api/problem';
import { queryKeys } from '../api/queryKeys';
import { openRepository } from '../api/repositories';
import { targetSearch } from '../changes/scope';

/**
 * Opens the repositories Burl was started for: once per page load, and again whenever a later launch was forwarded
 * to this instance (`launch-requested`, or `ready` after a lost connection). Shows the last opened one. An implicit
 * request (the current directory of a launch without a path) that is not a repository is dropped silently.
 * A `burl diff` target becomes the query string of the Changes view.
 */
export function useLaunchRequests(): Error | null {
  const queryClient = useQueryClient();
  const navigate = useNavigate();
  const [error, setError] = useState<Error | null>(null);
  const started = useRef(false);
  const queue = useRef(Promise.resolve());

  useEffect(() => {
    const openRequested = async () => {
      try {
        let lastRoute: string | null = null;
        for (const request of await takeLaunchRequests()) {
          try {
            lastRoute = `${(await openRepository(request.path)).id}/changes${targetSearch(request.target)}`;
          } catch (failure) {
            const notARepository = failure instanceof ApiError && failure.kind === 'not-a-repository';
            if (request.isExplicit || !notARepository) {
              throw failure;
            }
          }
        }
        if (lastRoute !== null) {
          await Promise.all([
            queryClient.invalidateQueries({ queryKey: queryKeys.repositories }),
            queryClient.invalidateQueries({ queryKey: queryKeys.settings }),
          ]);
          await navigate(`/repo/${lastRoute}`);
        }
      } catch (failure) {
        setError(failure instanceof Error ? failure : new Error(String(failure)));
      }
    };
    const process = () => {
      queue.current = queue.current.then(openRequested);
    };

    if (!started.current) {
      started.current = true;
      process();
    }

    let interrupted = false;
    const subscriptions = [
      subscribeAppEvent('ready', () => {
        if (interrupted) {
          interrupted = false;
          process();
        }
      }),
      subscribeAppEvent('error', () => {
        interrupted = true;
      }),
      subscribeAppEvent('launch-requested', process),
    ];
    return () => {
      subscriptions.forEach((unsubscribe) => {
        unsubscribe();
      });
    };
  }, [navigate, queryClient]);

  return error;
}
