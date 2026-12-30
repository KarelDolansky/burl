import { useQueryClient } from '@tanstack/react-query';
import { useCallback } from 'react';
import { ApiError, type ReplacedCommits } from '../api/problem';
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
import { useRepositoryStatus } from '../app/useRepositoryStatus';
import { useWriteRunner } from '../app/useWriteRunner';
import { useWorkingTreeGuard } from '../edit/useWorkingTreeGuard';

export type RemoteOperation = 'fetch' | 'pull' | 'push';

/** The operation running now and git's latest progress line. */
export interface RunningOperation {
  operation: RemoteOperation;
  progress: RemoteProgress | null;
  cancel: () => void;
}

export type RemoteOperations = ReturnType<typeof useRemoteOperations>;

/** A question the user answers before the operation goes on. The answer is meant for `branch` only. */
export type RemoteQuestion =
  | { kind: 'diverged'; branch: string }
  /** `hasMoved`: the user agreed to a push to `remote` already, but the branch was at another commit then. */
  | {
      kind: 'upstream-missing';
      branch: string;
      upstream: string | null;
      hasMoved: boolean;
      remote: string | null;
    }
  /** `remote` is where the push was asked to go; null: the branch's own remote. */
  | {
      kind: 'push-rejected';
      branch: string;
      remote: string | null;
      reason: string;
      output: string;
      /** What forcing the push would delete; null when that is not known. */
      replaced: ReplacedCommits | null;
    };

interface PullOptions {
  mode?: PullMode;
  /** The branch a question was about; without it the one shown as the current one. */
  branch?: string;
}

interface PushOptions {
  /** Where a branch without an upstream of the same name goes. */
  remote?: string | null;
  forceWithLease?: boolean;
  /** Like {@link PullOptions.branch}. */
  branch?: string;
  /** The commit that the user saw as the last one of the branch. */
  commit?: string;
  /** The question that this push answers. */
  question?: RemoteQuestion;
}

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
  const shownBranch = useRepositoryStatus(repoId).data?.branch.head ?? null;

  const run = useCallback(
    (
      operation: RemoteOperation,
      call: (operationId: string, signal: AbortSignal) => Promise<void>,
      remote: string | null = null,
      answered: RemoteQuestion | null = null,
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
          const problem = error instanceof ApiError ? error.problem : undefined;
          const branch = problem?.branch;
          if (error instanceof ApiError && typeof branch === 'string') {
            switch (error.kind) {
              case 'pull-not-fast-forward':
                setQuestion({ kind: 'diverged', branch });
                return;
              case 'upstream-missing':
                if (operation !== 'push') {
                  break;
                }
                setQuestion({
                  kind: 'upstream-missing',
                  branch,
                  upstream: problem?.upstream ?? null,
                  hasMoved: false,
                  remote: null,
                });
                return;
              case 'branch-moved':
                if (answered?.kind !== 'upstream-missing') {
                  break;
                }
                setQuestion({ ...answered, hasMoved: true, remote });
                return;
              case 'push-rejected':
                if (problem?.reason !== 'remote-rejected' && problem?.reason !== 'other') {
                  setQuestion({
                    kind: 'push-rejected',
                    branch,
                    remote,
                    reason: problem?.reason ?? 'other',
                    output: problem?.output ?? '',
                    replaced: problem?.replaced ?? null,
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
      ({ mode = 'Default', branch }: PullOptions = {}) => {
        const pulled = branch ?? shownBranch;
        guard('Pull', () => {
          run('pull', async (operationId, signal) => {
            await pull(repoId, pulled, mode, operationId, signal);
          });
        });
      },
      [guard, repoId, run, shownBranch],
    ),
    push: useCallback(
      ({ remote = null, forceWithLease = false, branch, commit, question: answered }: PushOptions = {}) => {
        const pushed = branch ?? shownBranch;
        run(
          'push',
          async (operationId, signal) => {
            await push(repoId, pushed, remote, commit ?? null, forceWithLease, operationId, signal);
          },
          remote,
          answered,
        );
      },
      [repoId, run, shownBranch],
    ),
    dismissFailure: runner.dismissFailure,
    dismissTrustRequest: runner.dismissTrustRequest,
    dismissQuestion: useCallback(() => {
      setQuestion(null);
    }, [setQuestion]),
  };
}
