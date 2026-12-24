import { useQueryClient } from '@tanstack/react-query';
import { useCallback } from 'react';
import { ApiError } from '../api/problem';
import { queryKeys } from '../api/queryKeys';
import {
  fetchRemote,
  operationProgressUrl,
  pull,
  push,
  subscribeProgress,
  type PullMode,
  type RemoteProgress,
} from '../api/remotes';
import { useRepositoryState } from '../app/useRepositoryState';
import { useWriteRunner } from '../app/useWriteRunner';
import { useWorkingTreeGuard } from '../edit/useWorkingTreeGuard';

export type RemoteOperation = 'fetch' | 'pull' | 'push';

/** The operation running now and git's latest progress line. */
export interface RunningOperation {
  operation: RemoteOperation;
  progress: RemoteProgress | null;
  cancel: () => void;
}

/** A question the user answers before the operation goes on. */
export type RemoteQuestion =
  | { kind: 'diverged'; output: string }
  | { kind: 'upstream-missing'; branch: string; upstream: string | null }
  /** `remote` is where the push was asked to go; null: the branch's own remote. */
  | { kind: 'push-rejected'; remote: string | null; reason: string; output: string };

function newOperationId(): string {
  return crypto.randomUUID();
}

/**
 * Fetch, pull and push of the current branch through {@link useWriteRunner}, with git's progress and cancellation.
 * Refusals that the user can resolve (diverged branches, no upstream, a rejected push) become a
 * {@link RemoteQuestion}. A pull that stops at conflicts leaves a merge or rebase in progress, shown by the operation
 * banner.
 */
export function useRemoteOperations(repoId: string) {
  const queryClient = useQueryClient();
  const runner = useWriteRunner<'remote'>(repoId, 'remote');
  const { perform } = runner;
  const [running, setRunning] = useRepositoryState<RunningOperation | null>(repoId, 'remote.running', null);
  const [question, setQuestion] = useRepositoryState<RemoteQuestion | null>(repoId, 'remote.question', null);
  const workingTree = useWorkingTreeGuard(repoId);
  const { guard } = workingTree;

  const run = useCallback(
    (
      operation: RemoteOperation,
      call: (operationId: string, signal: AbortSignal) => Promise<void>,
      remote: string | null = null,
    ) => {
      perform('remote', async () => {
        const operationId = newOperationId();
        const controller = new AbortController();
        const cancel = () => {
          controller.abort();
        };
        setQuestion(null);
        setRunning({ operation, progress: null, cancel });
        const subscription = subscribeProgress(operationProgressUrl(repoId, operationId), (progress) => {
          setRunning({ operation, progress, cancel });
        });
        try {
          await subscription.ready;
          await call(operationId, controller.signal);
          void queryClient.invalidateQueries({ queryKey: queryKeys.gitHubData(repoId) });
        } catch (error) {
          if (controller.signal.aborted) {
            return;
          }
          if (error instanceof ApiError) {
            const problem = error.problem;
            switch (error.kind) {
              case 'pull-not-fast-forward':
                setQuestion({ kind: 'diverged', output: problem?.output ?? '' });
                return;
              case 'upstream-missing':
                if (operation !== 'push') {
                  break;
                }
                setQuestion({
                  kind: 'upstream-missing',
                  branch: problem?.branch ?? '',
                  upstream: problem?.upstream ?? null,
                });
                return;
              case 'push-rejected':
                if (problem?.reason !== 'remote-rejected' && problem?.reason !== 'other') {
                  setQuestion({
                    kind: 'push-rejected',
                    remote,
                    reason: problem?.reason ?? 'other',
                    output: problem?.output ?? '',
                  });
                  return;
                }
                break;
              default:
                break;
            }
          }
          throw error;
        } finally {
          subscription.close();
          setRunning(null);
        }
      });
    },
    [perform, queryClient, repoId, setQuestion, setRunning],
  );

  return {
    /** Asks about unsaved edits before a pull; render it with the operation's other dialogs. */
    workingTreeDialog: workingTree.dialog,
    running,
    pending: runner.pending,
    failure: runner.failure?.error ?? null,
    trustRequest: runner.trustRequest,
    question,
    fetch: useCallback(() => {
      run('fetch', (operationId, signal) => fetchRemote(repoId, null, operationId, signal));
    }, [repoId, run]),
    /** Pulls after unsaved edits were saved or dropped. */
    pull: useCallback(
      (mode: PullMode = 'Default') => {
        guard('Pull', () => {
          run('pull', async (operationId, signal) => {
            await pull(repoId, mode, operationId, signal);
          });
        });
      },
      [guard, repoId, run],
    ),
    push: useCallback(
      (remote: string | null = null, forceWithLease = false) => {
        run(
          'push',
          async (operationId, signal) => {
            await push(repoId, remote, forceWithLease, operationId, signal);
          },
          remote,
        );
      },
      [repoId, run],
    ),
    dismissFailure: runner.dismissFailure,
    dismissTrustRequest: runner.dismissTrustRequest,
    dismissQuestion: useCallback(() => {
      setQuestion(null);
    }, [setQuestion]),
  };
}
