import { useQueryClient } from '@tanstack/react-query';
import { useEffect, useRef, useState } from 'react';
import { useNavigate } from 'react-router';
import { subscribeAppEvent, takeLaunchRequests, type LaunchRequest } from '../api/appInfo';
import { ApiError } from '../api/problem';
import { queryKeys } from '../api/queryKeys';
import { openRepository } from '../api/repositories';
import { restorePreviousTabsAtStartup } from '../api/appState';
import { targetSearch } from '../changes/scope';
import { compareSearch } from '../compare/compareUrl';
import { filesTargetSearch } from '../files/filesUrl';
import { historyTargetSearch } from '../history/historyUrl';
import { useApplyRestoredTabs } from '../tabs/useApplyRestoredTabs';
import { useTabSession } from '../tabs/useTabSession';

/**
 * Opens the repositories Burl was started for: once per page load, and again whenever a later launch was forwarded
 * to this instance (`launch-requested`, or `ready` after a lost connection). Shows the last opened one. An implicit
 * request (the current directory of a launch without a path) that is not a repository is dropped silently.
 * A `burl diff` target becomes the query string of the Changes view, a `burl log` or `burl show` target that of
 * the History view, a `burl blame` or `burl log -L` target that of the Files view, a `burl diff a..b` target that of
 * the Compare view. At the start of the window, a launch that opened no repository restores the tabs of the last
 * session instead.
 */
function launchRoute(id: string, request: LaunchRequest): string {
  if (request.compare !== null && request.compare !== undefined) {
    return `${id}/compare?${compareSearch(request.compare).toString()}`;
  }
  if (request.files !== null && request.files !== undefined) {
    return `${id}/files${filesTargetSearch(request.files)}`;
  }
  if (request.history !== null && request.history !== undefined) {
    return `${id}/history${historyTargetSearch(request.history)}`;
  }
  return `${id}/changes${targetSearch(request.target)}`;
}

export function useLaunchRequests(): Error | null {
  const queryClient = useQueryClient();
  const navigate = useNavigate();
  const [error, setError] = useState<Error | null>(null);
  const started = useRef(false);
  const queue = useRef(Promise.resolve());
  const session = useTabSession();
  const applyRestoredTabs = useApplyRestoredTabs();

  useEffect(() => {
    const openRequested = async (atStartup: boolean) => {
      try {
        let lastRoute: string | null = null;
        for (const request of await takeLaunchRequests()) {
          try {
            const { id } = await openRepository(request.path);
            lastRoute = launchRoute(id, request);
          } catch (failure) {
            const notARepository = failure instanceof ApiError && failure.kind === 'not-a-repository';
            if (request.isExplicit || !notARepository) {
              throw failure;
            }
          }
        }
        if (atStartup) {
          const restored = await restorePreviousTabsAtStartup();
          if (restored.tabs.length > 0 || restored.skipped.length > 0) {
            await applyRestoredTabs(restored);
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
      } finally {
        if (atStartup) {
          session.settleStartup();
        }
      }
    };
    const process = (atStartup = false) => {
      queue.current = queue.current.then(() => openRequested(atStartup));
    };

    if (!started.current) {
      started.current = true;
      process(true);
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
      subscribeAppEvent('launch-requested', () => {
        process();
      }),
    ];
    return () => {
      subscriptions.forEach((unsubscribe) => {
        unsubscribe();
      });
    };
  }, [applyRestoredTabs, navigate, queryClient, session]);

  return error;
}
