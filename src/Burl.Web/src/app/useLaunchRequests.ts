import { useQueryClient } from '@tanstack/react-query';
import { useEffect, useRef, useState } from 'react';
import { useNavigate } from 'react-router';
import { appEventsUrl, takeLaunchRequests } from '../api/appInfo';
import { ApiError } from '../api/problem';
import { queryKeys } from '../api/queryKeys';
import { openRepository } from '../api/repositories';

/**
 * Opens the repositories Burl was started for: once per page load, and again whenever a later launch was forwarded
 * to this instance (`launch-requested`, or `ready` after a lost connection). Shows the last opened one. An implicit
 * request (the current directory of a launch without a path) that is not a repository is dropped silently.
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
        let lastOpened: string | null = null;
        for (const request of await takeLaunchRequests()) {
          try {
            lastOpened = (await openRepository(request.path)).id;
          } catch (failure) {
            const notARepository = failure instanceof ApiError && failure.kind === 'not-a-repository';
            if (request.isExplicit || !notARepository) {
              throw failure;
            }
          }
        }
        if (lastOpened !== null) {
          await Promise.all([
            queryClient.invalidateQueries({ queryKey: queryKeys.repositories }),
            queryClient.invalidateQueries({ queryKey: queryKeys.settings }),
          ]);
          await navigate(`/repo/${lastOpened}/changes`);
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

    const source = new EventSource(appEventsUrl);
    let interrupted = false;
    source.addEventListener('ready', () => {
      if (interrupted) {
        interrupted = false;
        process();
      }
    });
    source.addEventListener('error', () => {
      interrupted = true;
    });
    source.addEventListener('launch-requested', process);
    return () => {
      source.close();
    };
  }, [navigate, queryClient]);

  return error;
}
