import { useCallback, useRef, useState } from 'react';
import { ApiError } from '../api/problem';
import {
  fetchRemote,
  pull,
  push,
  subscribeProgress,
  type PullMode,
  type PullResponse,
  type RemoteProgress,
} from '../api/remotes';
import { useWriteRunner } from '../app/useWriteRunner';
import { useWorkingTreeGuard } from '../edit/useWorkingTreeGuard';

export type RemoteOperation = 'fetch' | 'pull' | 'push';

/** The operation running now and git's latest progress line. */
export interface RunningOperation {
  operation: RemoteOperation;
  progress: RemoteProgress | null;
}

/** A question the user answers before the operation goes on. */
export type RemoteQuestion =
  | { kind: 'diverged'; output: string }
  | { kind: 'upstream-missing'; branch: string; upstream: string | null }
  | { kind: 'push-rejected'; reason: string; output: string };

function newOperationId(): string {
  return crypto.randomUUID();
}

/**
 * Fetch, pull and push of the current branch through {@link useWriteRunner}, with git's progress and cancellation.
 * Refusals that the user can resolve (diverged branches, no upstream, a rejected push) become a
 * {@link RemoteQuestion}; a pull that stopped with conflicts is kept as `stoppedIn`.
 */
export function useRemoteOperations(repoId: string) {
  const runner = useWriteRunner<'remote'>(repoId);
  const { perform } = runner;
  const [running, setRunning] = useState<RunningOperation | null>(null);
  const [question, setQuestion] = useState<RemoteQuestion | null>(null);
  const [stoppedIn, setStoppedIn] = useState<PullResponse['stoppedIn']>(null);
  const abort = useRef<AbortController | null>(null);
  const workingTree = useWorkingTreeGuard(repoId);
  const { guard } = workingTree;

  const run = useCallback(
    (operation: RemoteOperation, call: (operationId: string, signal: AbortSignal) => Promise<void>) => {
      perform('remote', async () => {
        const operationId = newOperationId();
        const controller = new AbortController();
        abort.current = controller;
        setQuestion(null);
        setStoppedIn(null);
        setRunning({ operation, progress: null });
        const subscription = subscribeProgress(repoId, operationId, (progress) => {
          setRunning({ operation, progress });
        });
        try {
          await subscription.ready;
          await call(operationId, controller.signal);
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
          abort.current = null;
          setRunning(null);
        }
      });
    },
    [perform, repoId],
  );

  return {
    /** Asks about unsaved edits before a pull; render it with the operation's other dialogs. */
    workingTreeDialog: workingTree.dialog,
    running,
    pending: runner.pending,
    failure: runner.failure?.error ?? null,
    trustRequest: runner.trustRequest,
    question,
    stoppedIn,
    fetch: useCallback(() => {
      run('fetch', (operationId, signal) => fetchRemote(repoId, null, operationId, signal));
    }, [repoId, run]),
    /** Pulls after unsaved edits were saved or dropped. */
    pull: useCallback(
      (mode: PullMode = 'Default') => {
        guard('Pull', () => {
          run('pull', async (operationId, signal) => {
            setStoppedIn((await pull(repoId, mode, operationId, signal)).stoppedIn);
          });
        });
      },
      [guard, repoId, run],
    ),
    push: useCallback(
      (remote: string | null = null, forceWithLease = false) => {
        run('push', async (operationId, signal) => {
          await push(repoId, remote, forceWithLease, operationId, signal);
        });
      },
      [repoId, run],
    ),
    cancel: useCallback(() => {
      abort.current?.abort();
    }, []),
    dismissFailure: runner.dismissFailure,
    dismissTrustRequest: runner.dismissTrustRequest,
    dismissQuestion: useCallback(() => {
      setQuestion(null);
    }, []),
    dismissStoppedIn: useCallback(() => {
      setStoppedIn(null);
    }, []),
  };
}
