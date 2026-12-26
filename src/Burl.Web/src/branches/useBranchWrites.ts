import { useCallback } from 'react';
import {
  createBranch,
  createTag,
  deleteBranch,
  deleteTag,
  detachHead,
  renameBranch,
  resetBranch,
  switchBranch,
  type ResetMode,
} from '../api/branches';
import { ApiError } from '../api/problem';
import { publishedOn, type PublishedOn } from '../app/publishedOn';
import { useRepositoryState } from '../app/useRepositoryState';
import { useWriteRunner } from '../app/useWriteRunner';

/** A branch git did not delete because its commits are not merged; the user may delete it anyway. */
export interface UnmergedBranch {
  branch: string;
  /** Its last commit. */
  commit: string;
}

/** A move of the current branch from one commit to another. */
export interface BranchReset {
  head: string;
  target: string;
  mode: ResetMode;
}

/** A reset not done because a remote branch has commits that would leave the branch; the user may do it anyway. */
export interface PublishedReset extends BranchReset, PublishedOn {}

/**
 * Switches, creates, renames, resets and deletes branches and tags through {@link useWriteRunner}. Deleting an
 * unmerged branch becomes an {@link UnmergedBranch}, and a reset that takes pushed commits off the branch a
 * {@link PublishedReset}, for the user to confirm. `name` keeps places shown at the same time apart.
 */
export function useBranchWrites(repoId: string, name: string) {
  const runner = useWriteRunner<'branch'>(repoId, name);
  const { perform } = runner;
  const [unmerged, setUnmerged] = useRepositoryState<UnmergedBranch | null>(repoId, `${name}.unmerged`, null);
  const [publishedReset, setPublishedReset] = useRepositoryState<PublishedReset | null>(
    repoId,
    `${name}.published-reset`,
    null,
  );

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
    publishedReset,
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
      (branch: string, unmergedCommit: string | null) => {
        run(async () => {
          setUnmerged(null);
          try {
            await deleteBranch(repoId, branch, unmergedCommit);
          } catch (error) {
            if (error instanceof ApiError && error.kind === 'branch-not-merged') {
              setUnmerged({ branch, commit: error.problem?.commit ?? '' });
              return;
            }
            throw error;
          }
        });
      },
      [repoId, run, setUnmerged],
    ),
    reset: useCallback(
      (reset: BranchReset, evenIfPublished: boolean) => {
        run(async () => {
          setPublishedReset(null);
          try {
            await resetBranch(repoId, reset.head, reset.target, reset.mode, evenIfPublished);
          } catch (error) {
            const published = publishedOn(error);
            if (published !== null) {
              setPublishedReset({ ...reset, ...published });
              return;
            }
            throw error;
          }
        });
      },
      [repoId, run, setPublishedReset],
    ),
    createTag: useCallback(
      (tag: string, commit: string, message: string | null) => {
        run(() => createTag(repoId, tag, commit, message));
      },
      [repoId, run],
    ),
    deleteTag: useCallback(
      (tag: string, commit: string) => {
        run(() => deleteTag(repoId, tag, commit));
      },
      [repoId, run],
    ),
    dismissFailure: runner.dismissFailure,
    dismissTrustRequest: runner.dismissTrustRequest,
    dismissPublishedReset: useCallback(() => {
      setPublishedReset(null);
    }, [setPublishedReset]),
    dismissUnmerged: useCallback(() => {
      setUnmerged(null);
    }, [setUnmerged]),
  };
}
