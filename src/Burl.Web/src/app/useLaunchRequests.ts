import { useQueryClient } from '@tanstack/react-query';
import { useEffect, useRef, useState } from 'react';
import { useNavigate } from 'react-router';
import { takeLaunchRequests } from '../api/appInfo';
import { ApiError } from '../api/problem';
import { queryKeys } from '../api/queryKeys';
import { openRepository } from '../api/repositories';

/**
 * Opens the repositories Burl was started for, once per page load, and shows the last one. An implicit request
 * (the current directory of a launch without a path) that is not a repository is dropped silently.
 */
export function useLaunchRequests(): Error | null {
  const queryClient = useQueryClient();
  const navigate = useNavigate();
  const [error, setError] = useState<Error | null>(null);
  const started = useRef(false);

  useEffect(() => {
    if (started.current) {
      return;
    }
    started.current = true;

    void (async () => {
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
    })();
  }, [navigate, queryClient]);

  return error;
}
