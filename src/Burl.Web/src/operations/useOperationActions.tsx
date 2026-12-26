import { useState, type ReactNode } from 'react';
import { cherryPick, merge, rebase, revertCommit } from '../api/operations';
import { useWriteRunner } from '../app/useWriteRunner';
import { WriteTrustDialog } from '../changes/WriteTrustDialog';
import { useWorkingTreeGuard } from '../edit/useWorkingTreeGuard';
import { ConfirmDialog } from '../ui/ConfirmDialog';
import type { MenuAction } from '../ui/ContextMenu';
import { useOperation } from './useOperation';

interface Start {
  kind: 'merge' | 'rebase' | 'cherry-pick' | 'revert';
  revision: string;
  label: string;
  branch: string;
}

const starts = { merge, rebase, 'cherry-pick': cherryPick, revert: revertCommit };

/** The texts of the question asked before an operation. */
function question({ kind, label, branch }: Start): { title: string; confirmLabel: string; detail: string } {
  switch (kind) {
    case 'merge':
      return {
        title: `Merge ${label} into ${branch}?`,
        confirmLabel: 'Merge',
        detail:
          'The branch moves forward, or gets a merge commit. Conflicts stop the merge for you to resolve in Changes.',
      };
    case 'rebase':
      return {
        title: `Rebase ${branch} onto ${label}?`,
        confirmLabel: 'Rebase',
        detail: `The commits of ${branch} are applied again on top of ${label} and get new ids. Conflicts stop the rebase for you to resolve in Changes.`,
      };
    case 'cherry-pick':
      return {
        title: `Cherry-pick ${label} onto ${branch}?`,
        confirmLabel: 'Cherry-pick',
        detail: `${branch} gets a new commit with the same changes, message and author. Conflicts stop it for you to resolve in Changes.`,
      };
    case 'revert':
      return {
        title: `Revert ${label} on ${branch}?`,
        confirmLabel: 'Revert',
        detail: `${branch} gets a new commit that takes the changes back; the commit itself stays in the history. Conflicts stop it for you to resolve in Changes.`,
      };
  }
}

/**
 * Starts a merge into, a rebase of, a cherry-pick onto or a revert on the current branch, for the menus of any view. Each asks first, then saves or
 * drops unsaved edits; a refusal for trust asks to trust the repository. One that stops at conflicts is
 * continued from the operation banner. Render `dialogs`; `onDone` gets the focus back after a dialog closes.
 */
export function useOperationActions(repoId: string, hasWorkingTree: boolean, onDone: () => void) {
  const runner = useWriteRunner<'operation'>(repoId, 'operations');
  const { status } = useOperation(repoId);
  const workingTree = useWorkingTreeGuard(repoId, onDone);
  const [start, setStart] = useState<Start | null>(null);
  const branch = status?.branch.head ?? null;

  const closed = () => {
    setStart(null);
    onDone();
  };

  const run = (chosen: Start) => {
    workingTree.guard(question(chosen).confirmLabel, () => {
      runner.perform('operation', async () => {
        await starts[chosen.kind](repoId, chosen.branch, chosen.revision);
      });
    });
  };

  /** Why no operation can start, or null. */
  const blocker = (): string | null => {
    if (runner.pending) {
      return 'Another change is running.';
    }
    if (!hasWorkingTree) {
      return 'The repository has no working tree.';
    }
    if (status === undefined) {
      return 'Loading…';
    }
    if (status.operation !== null) {
      return 'Another operation is in progress.';
    }
    return branch === null ? 'Check out a branch first.' : null;
  };

  const action = (
    kind: Start['kind'],
    text: string,
    revision: string,
    label: string,
    reason: string | null,
  ) => ({
    label: text,
    ...(reason === null ? {} : { disabled: true, title: reason }),
    onSelect: () => {
      if (branch !== null) {
        setStart({ kind, revision, label, branch });
      }
    },
  });

  const dialogs: ReactNode = (
    <>
      {start !== null && (
        <ConfirmDialog
          title={question(start).title}
          confirmLabel={question(start).confirmLabel}
          onCancel={closed}
          onConfirm={() => {
            const chosen = start;
            closed();
            run(chosen);
          }}
        >
          <p className="text-muted">{question(start).detail}</p>
        </ConfirmDialog>
      )}
      {workingTree.dialog}
      {runner.trustRequest !== null && (
        <WriteTrustDialog
          repoId={repoId}
          settings={runner.trustRequest.settings}
          onCancel={() => {
            runner.dismissTrustRequest();
            onDone();
          }}
          onTrusted={() => {
            const { retry } = runner.trustRequest ?? { retry: () => undefined };
            runner.dismissTrustRequest();
            retry();
            onDone();
          }}
        />
      )}
    </>
  );

  return {
    dialogs,
    pending: runner.pending,
    failure: runner.failure?.error ?? null,
    dismissFailure: runner.dismissFailure,
    blocker,
    /**
     * Menu actions that merge `revision` (a commit id or full ref name, described as `label`) into the current
     * branch, or rebase the current branch onto it. `isCurrent` marks the current branch or its commit.
     */
    menuActions: (revision: string, label: string, isCurrent = false): MenuAction[] => {
      const reason = blocker() ?? (isCurrent ? 'The current branch already points here.' : null);
      const current = branch ?? 'the current branch';
      return [
        action('merge', `Merge ${label} into ${current}…`, revision, label, reason),
        action('rebase', `Rebase ${current} onto ${label}…`, revision, label, reason),
      ];
    },
    /** Menu actions that apply one commit to the current branch, or take it back there. */
    commitActions: (commit: { id: string; parents: readonly string[] }, isCurrent: boolean): MenuAction[] => {
      const label = `commit ${commit.id.slice(0, 7)}`;
      const reason =
        blocker() ?? (commit.parents.length > 1 ? 'A merge commit has more than one side to take.' : null);
      return [
        action(
          'cherry-pick',
          `Cherry-pick onto ${branch ?? 'the current branch'}…`,
          commit.id,
          label,
          reason ?? (isCurrent ? 'The current branch already points here.' : null),
        ),
        action('revert', 'Revert…', commit.id, label, reason),
      ];
    },
  };
}
