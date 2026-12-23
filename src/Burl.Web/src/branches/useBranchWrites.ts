import { useCallback } from 'react';
import { createBranch, deleteBranch, detachHead, renameBranch, switchBranch } from '../api/branches';
import { ApiError } from '../api/problem';
import { useRepositoryState } from '../app/useRepositoryState';
import { useWriteRunner } from '../app/useWriteRunner';

/** A branch git did not delete because its commits are not merged; the user may delete it anyway. */
export interface UnmergedBranch {
  branch: string;
  output: string;
}

/**
 * Switches, creates, renames and deletes branches through {@link useWriteRunner}. Deleting an unmerged branch
 * becomes an {@link UnmergedBranch} for the user to confirm. `name` keeps places shown at the same time apart.
 */
export function useBranchWrites(repoId: string, name: string) {
  const runner = useWriteRunner<'branch'>(repoId, name);
  const { perform } = runner;
  const [unmerged, setUnmerged] = useRepositoryState<UnmergedBranch | null>(repoId, `${name}.unmerged`, null);

  const run = useCallback(
    (write: () => Promise<void>) => {
      perform('branch', write);
    },
    [perform],
  );

  return {
    pending: runner.pending,
    failure: runner.failure?.error ?? null,
    trustRequest: runner.trustRequest,
    unmerged,
    switchTo: useCallback(
      (branch: string) => {
        run(() => switchBranch(repoId, branch));
      },
      [repoId, run],
    ),
    detach: useCallback(
      (commit: string) => {
        run(() => detachHead(repoId, commit));
      },
      [repoId, run],
    ),
    create: useCallback(
      (name: string, startPoint: string, switchTo: boolean) => {
        run(() => createBranch(repoId, name, startPoint, switchTo));
      },
      [repoId, run],
    ),
    rename: useCallback(
      (branch: string, newName: string) => {
        run(() => renameBranch(repoId, branch, newName));
      },
      [repoId, run],
    ),
    remove: useCallback(
      (branch: string, force: boolean) => {
        run(async () => {
          setUnmerged(null);
          try {
            await deleteBranch(repoId, branch, force);
          } catch (error) {
            if (error instanceof ApiError && error.kind === 'branch-not-merged') {
              setUnmerged({ branch, output: error.problem?.output ?? '' });
              return;
            }
            throw error;
          }
        });
      },
      [repoId, run, setUnmerged],
    ),
    dismissFailure: runner.dismissFailure,
    dismissTrustRequest: runner.dismissTrustRequest,
    dismissUnmerged: useCallback(() => {
      setUnmerged(null);
    }, [setUnmerged]),
  };
}
