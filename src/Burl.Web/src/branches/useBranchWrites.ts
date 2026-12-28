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

/** What a switch checks out: a branch, a commit without one, or a branch that it creates. */
export type Checkout =
  | { kind: 'switch'; branch: string }
  | { kind: 'detach'; commit: string }
  | { kind: 'create'; name: string; startPoint: string };

/** A switch not done because no branch or tag has the checked-out commits; the user may leave them or keep them. */
export interface LeftCommits {
  checkout: Checkout;
  /** The last of them. */
  commit: string;
  /** How many there are, or null when git could not tell. */
  count: number | null;
}

function runCheckout(repoId: string, checkout: Checkout, leftCommit: string | null): Promise<void> {
  switch (checkout.kind) {
    case 'switch':
      return switchBranch(repoId, checkout.branch, leftCommit);
    case 'detach':
      return detachHead(repoId, checkout.commit, leftCommit);
    case 'create':
      return createBranch(repoId, checkout.name, checkout.startPoint, true, leftCommit);
  }
}

/** A move of the current branch from one commit to another. */
export interface BranchReset {
  /** The branch the user saw as the current one, or null for a detached HEAD. */
  branch: string | null;
  head: string;
  target: string;
  mode: ResetMode;
}

/** A reset not done because a remote branch has commits that would leave the branch; the user may do it anyway. */
export interface PublishedReset extends BranchReset, PublishedOn {}

/**
 * Switches, creates, renames, resets and deletes branches and tags through {@link useWriteRunner}. Deleting an
 * unmerged branch becomes an {@link UnmergedBranch}, a reset that takes pushed commits off the branch a
 * {@link PublishedReset}, and a switch away from commits without a branch {@link LeftCommits}, for the user to confirm. `name` keeps places shown at the same time apart.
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

  const [leftCommits, setLeftCommits] = useRepositoryState<LeftCommits | null>(
    repoId,
    `${name}.left-commits`,
    null,
  );

  const run = useCallback(
    (write: () => Promise<void>) => {
      perform('branch', write);
    },
    [perform],
  );

  const checkOut = useCallback(
    async (checkout: Checkout, leftCommit: string | null) => {
      setLeftCommits(null);
      try {
        await runCheckout(repoId, checkout, leftCommit);
      } catch (error) {
        if (error instanceof ApiError && error.kind === 'commits-left-behind') {
          const { commit = '', count = null } = error.problem ?? {};
          setLeftCommits({ checkout, commit, count });
          return;
        }
        throw error;
      }
    },
    [repoId, setLeftCommits],
  );

  return {
    pending: runner.pending,
    failure: runner.failure?.error ?? null,
    trustRequest: runner.trustRequest,
    unmerged,
    publishedReset,
    leftCommits,
    switchTo: useCallback(
      (branch: string) => {
        run(() => checkOut({ kind: 'switch', branch }, null));
      },
      [checkOut, run],
    ),
    detach: useCallback(
      (commit: string) => {
        run(() => checkOut({ kind: 'detach', commit }, null));
      },
      [checkOut, run],
    ),
    create: useCallback(
      (name: string, startPoint: string, switchTo: boolean) => {
        run(() =>
          switchTo
            ? checkOut({ kind: 'create', name, startPoint }, null)
            : createBranch(repoId, name, startPoint, false, null),
        );
      },
      [checkOut, repoId, run],
    ),
    /** Goes on with the switch and leaves the commits. */
    leave: useCallback(
      ({ checkout, commit }: LeftCommits) => {
        run(() => checkOut(checkout, commit));
      },
      [checkOut, run],
    ),
    /** Goes on with the switch after it created the branch `name` for the commits. */
    keep: useCallback(
      ({ checkout, commit }: LeftCommits, name: string) => {
        run(async () => {
          setLeftCommits(null);
          await createBranch(repoId, name, commit, false, null);
          await checkOut(checkout, null);
        });
      },
      [checkOut, repoId, run, setLeftCommits],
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
            await resetBranch(repoId, reset.branch, reset.head, reset.target, reset.mode, evenIfPublished);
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
    dismissLeftCommits: useCallback(() => {
      setLeftCommits(null);
    }, [setLeftCommits]),
    dismissPublishedReset: useCallback(() => {
      setPublishedReset(null);
    }, [setPublishedReset]),
    dismissUnmerged: useCallback(() => {
      setUnmerged(null);
    }, [setUnmerged]),
  };
}
