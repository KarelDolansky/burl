import { useQueryClient } from '@tanstack/react-query';
import { useCallback } from 'react';
import type { CommandSetting } from '../api/changes';
import { ApiError } from '../api/problem';
import { queryKeys } from '../api/queryKeys';
import { useRepositoryStates, useStateValue } from './useRepositoryState';

/** A write refused because the repository defines programs the user has not trusted; `retry` runs it again. */
export interface TrustRequest {
  settings: CommandSetting[];
  retry: () => void;
}

/** A failed write; `kind` says where it is shown. */
export interface WriteFailure<Kind extends string> {
  kind: Kind;
  error: Error;
}

interface WriterState<Kind extends string> {
  pending: boolean;
  failure: WriteFailure<Kind> | null;
  trustRequest: TrustRequest | null;
}

const idle: WriterState<never> = { pending: false, failure: null, trustRequest: null };

function asError(error: unknown): Error {
  return error instanceof Error ? error : new Error(String(error));
}

/**
 * Runs writes to a repository one at a time. Afterwards every query of the repository is refetched, because the
 * write may have changed anything. A write refused for trust becomes a {@link TrustRequest} that can run it again;
 * other failures are kept until dismissed or the next write. All of it belongs to the repository and to `name`, so it
 * stays when the view or the tab is left; views shown at the same time use different names.
 */
export function useWriteRunner<Kind extends string>(repoId: string, name: string) {
  const queryClient = useQueryClient();
  const repository = useRepositoryStates().of(repoId);
  const stateName = `writer.${name}`;
  const state = useStateValue<WriterState<Kind>>(repository, stateName, idle);

  const update = useCallback(
    (change: Partial<WriterState<Kind>>) => {
      repository.set(stateName, { ...repository.get<WriterState<Kind>>(stateName, idle), ...change });
    },
    [repository, stateName],
  );

  const run = useCallback(
    async (kind: Kind, write: () => Promise<void>, retry: () => void): Promise<void> => {
      if (repository.get<WriterState<Kind>>(stateName, idle).pending) {
        return;
      }
      update({ pending: true, failure: null });
      try {
        await write();
      } catch (error) {
        if (error instanceof ApiError && error.kind === 'writes-not-allowed') {
          update({
            trustRequest: {
              settings: [
                ...(error.problem?.commandSettings ?? []),
                ...(error.problem?.writeCommandSettings ?? []),
              ],
              retry,
            },
          });
        } else {
          update({ failure: { kind, error: asError(error) } });
        }
      } finally {
        update({ pending: false });
        await queryClient.invalidateQueries({ queryKey: queryKeys.repository(repoId) });
      }
    },
    [queryClient, repoId, repository, stateName, update],
  );

  /** Runs `write`; a trust refusal offers to run it again once the repository is trusted. */
  const perform = useCallback(
    (kind: Kind, write: () => Promise<void>) => {
      const attempt = () => {
        void run(kind, write, attempt);
      };
      attempt();
    },
    [run],
  );

  return {
    ...state,
    perform,
    dismissFailure: useCallback(() => {
      update({ failure: null });
    }, [update]),
    dismissTrustRequest: useCallback(() => {
      update({ trustRequest: null });
    }, [update]),
  };
}
