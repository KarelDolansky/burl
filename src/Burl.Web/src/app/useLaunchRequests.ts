import { useQueryClient } from '@tanstack/react-query';
import { useCallback, useEffect, useRef, useState } from 'react';
import { useLocation, useNavigate } from 'react-router';
import { subscribeAppEvent, takeLaunchRequests, type LaunchRequest } from '../api/appInfo';
import { ApiError } from '../api/problem';
import { queryKeys } from '../api/queryKeys';
import { openRepository } from '../api/repositories';
import { restorePreviousTabs, restorePreviousTabsAtStartup } from '../api/appState';
import { targetSearch } from '../changes/scope';
import { compareSearch } from '../compare/compareUrl';
import { filesTargetSearch } from '../files/filesUrl';
import { historyTargetSearch } from '../history/historyUrl';
import { useRestoreTabs } from '../tabs/useRestoreTabs';
import { useTabSession } from '../tabs/useTabSession';

function asError(failure: unknown): Error {
  return failure instanceof Error ? failure : new Error(String(failure));
}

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

/**
 * Opens the repositories Burl was started for: once per page load, and again whenever a later launch was forwarded
 * to this instance (`launch-requested`, or `ready` after a lost connection). Shows the last opened one. An implicit
 * request (the current directory of a launch without a path) that is not a repository is dropped silently.
 * A `burl diff` target becomes the query string of the Changes view, a `burl log` or `burl show` target that of
 * the History view, a `burl blame` or `burl log -L` target that of the Files view, a `burl diff a..b` target that of
 * the Compare view. A request that fails does not stop the others. At the start of the window, a launch that opened no
 * repository restores the tabs of the last session instead: first those that open at once, then the ones on servers and
 * slow drives, which keep neither the first ones nor a later launch waiting.
 */
export function useLaunchRequests(): { errors: readonly Error[]; dismiss: (error: Error) => void } {
  const queryClient = useQueryClient();
  const navigate = useNavigate();
  const [errors, setErrors] = useState<readonly Error[]>([]);
  const started = useRef(false);
  const startPage = useRef(useLocation().pathname);
  const queue = useRef(Promise.resolve());
  const session = useTabSession();
  const restoreTabs = useRestoreTabs();

  useEffect(() => {
    const report = (failure: unknown) => {
      setErrors((current) => [...current, asError(failure)]);
    };
    const openAll = async (): Promise<string | null> => {
      let lastRoute: string | null = null;
      for (const request of await takeLaunchRequests()) {
        try {
          const { id } = await openRepository(request.path);
          lastRoute = launchRoute(id, request);
        } catch (failure) {
          const notARepository = failure instanceof ApiError && failure.kind === 'not-a-repository';
          if (request.isExplicit || !notARepository) {
            report(failure);
          }
        }
      }
      return lastRoute;
    };
    const restoreLastSession = async () => {
      const from = startPage.current;
      let slowTabs: Promise<unknown> = Promise.resolve();
      try {
        const near = await restoreTabs(restorePreviousTabsAtStartup, { from });
        if (near.waiting > 0) {
          slowTabs = restoreTabs(restorePreviousTabs, { from, after: near });
        }
      } catch (failure) {
        report(failure);
      }
      void slowTabs.catch(report).finally(() => {
        session.settleStartup();
      });
    };
    const openRequested = async (atStartup: boolean) => {
      const lastRoute = await openAll().catch((failure: unknown) => {
        report(failure);
        return null;
      });
      if (atStartup) {
        await restoreLastSession();
      }
      if (lastRoute !== null) {
        await Promise.all([
          queryClient.invalidateQueries({ queryKey: queryKeys.repositories }),
          queryClient.invalidateQueries({ queryKey: queryKeys.settings }),
        ]);
        await navigate(`/repo/${lastRoute}`);
      }
    };
    const process = (atStartup = false) => {
      queue.current = queue.current.then(() => openRequested(atStartup)).catch(report);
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
  }, [navigate, queryClient, restoreTabs, session]);

  const dismiss = useCallback((error: Error) => {
    setErrors((current) => current.filter((other) => other !== error));
  }, []);
  return { errors, dismiss };
}
