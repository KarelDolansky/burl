import { useQueryClient } from '@tanstack/react-query';
import { useCallback } from 'react';
import type { CommandSetting } from '../api/changes';
import { ApiError } from '../api/problem';
import { refreshRepository } from '../api/refreshRepository';
import { useEditBuffers } from '../edit/useEditBuffers';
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

/** A write with what runs it again after a trust refusal. */
interface Attempt<Kind extends string> {
  kind: Kind;
  write: () => Promise<void>;
  retry: () => void;
}

interface WriterState<Kind extends string> {
  pending: boolean;
  /** Writes started while another one runs, in order. */
  waiting: readonly Attempt<Kind>[];
  failure: WriteFailure<Kind> | null;
  trustRequest: TrustRequest | null;
}

const idle: WriterState<never> = { pending: false, waiting: [], failure: null, trustRequest: null };

function asError(error: unknown): Error {
  return error instanceof Error ? error : new Error(String(error));
}

/**
 * Runs writes to a repository one at a time; one started meanwhile waits for its turn and is given up when a write
 * before it fails. A write waits for the files that are being saved: staging right after `Ctrl+S` takes the new text.
 * After each write every query of the repository is refetched, because it may have changed anything. A write refused
 * for trust becomes a {@link TrustRequest} that can run it again; other failures are kept until dismissed or the next
 * write. All of it belongs to the repository and to `name`, so it stays when the view or the tab is left; views shown
 * at the same time use different names.
 */
export function useWriteRunner<Kind extends string>(repoId: string, name: string) {
  const queryClient = useQueryClient();
  const buffers = useEditBuffers();
  const repository = useRepositoryStates().of(repoId);
  const stateName = `writer.${name}`;
  const state = useStateValue<WriterState<Kind>>(repository, stateName, idle);

  const update = useCallback(
    (change: Partial<WriterState<Kind>>) => {
      repository.set(stateName, { ...repository.get<WriterState<Kind>>(stateName, idle), ...change });
    },
    [repository, stateName],
  );

  /** Runs one write and says whether it succeeded; a failure is kept in the state. */
  const attempt = useCallback(
    async ({ kind, write, retry }: Attempt<Kind>): Promise<boolean> => {
      try {
        const saves = buffers.runningSaves(repoId);
        if (saves !== null) {
          await saves;
        }
        await write();
        return true;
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
        return false;
      }
    },
    [buffers, repoId, update],
  );

  const run = useCallback(
    async (first: Attempt<Kind>): Promise<void> => {
      const { pending, waiting } = repository.get<WriterState<Kind>>(stateName, idle);
      if (pending) {
        update({ waiting: [...waiting, first] });
        return;
      }
      update({ pending: true, failure: null });
      let next: Attempt<Kind> | undefined = first;
      while (next !== undefined) {
        const succeeded = await attempt(next);
        const left: readonly Attempt<Kind>[] = succeeded
          ? repository.get<WriterState<Kind>>(stateName, idle).waiting
          : [];
        next = left[0];
        update({ pending: next !== undefined, waiting: left.slice(1) });
        void refreshRepository(queryClient, repoId);
      }
    },
    [attempt, queryClient, repoId, repository, stateName, update],
  );

  /** Runs `write`; a trust refusal offers to run it again once the repository is trusted. */
  const perform = useCallback(
    (kind: Kind, write: () => Promise<void>) => {
      const start = () => {
        void run({ kind, write, retry: start });
      };
      start();
    },
    [run],
  );

  return {
    pending: state.pending,
    failure: state.failure,
    trustRequest: state.trustRequest,
    perform,
    dismissFailure: useCallback(() => {
      update({ failure: null });
    }, [update]),
    dismissTrustRequest: useCallback(() => {
      update({ trustRequest: null });
    }, [update]),
  };
}
