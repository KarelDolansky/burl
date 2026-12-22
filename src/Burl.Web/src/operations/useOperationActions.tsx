import { useState, type ReactNode } from 'react';
import { merge, rebase } from '../api/operations';
import { useWriteRunner } from '../app/useWriteRunner';
import { WriteTrustDialog } from '../changes/WriteTrustDialog';
import { useWorkingTreeGuard } from '../edit/useWorkingTreeGuard';
import { ConfirmDialog } from '../ui/ConfirmDialog';
import type { MenuAction } from '../ui/ContextMenu';
import { useOperation } from './useOperation';

interface Start {
  kind: 'merge' | 'rebase';
  revision: string;
  label: string;
  branch: string;
}

/**
 * Starts a merge into, or a rebase of, the current branch, for the menus of any view. Each asks first, then saves or
 * drops unsaved edits; a refusal for trust asks to trust the repository. A merge or rebase that stops at conflicts is
 * continued from the operation banner. Render `dialogs`; `onDone` gets the focus back after a dialog closes.
 */
export function useOperationActions(repoId: string, hasWorkingTree: boolean, onDone: () => void) {
  const runner = useWriteRunner<'operation'>(repoId, 'operations');
  const { summary } = useOperation(repoId);
  const workingTree = useWorkingTreeGuard(repoId, onDone);
  const [start, setStart] = useState<Start | null>(null);
  const branch = summary?.branch.head ?? null;

  const closed = () => {
    setStart(null);
    onDone();
  };

  const run = ({ kind, revision, label }: Start) => {
    const action = kind === 'merge' ? `Merge ${label}` : `Rebase onto ${label}`;
    workingTree.guard(action, () => {
      runner.perform('operation', async () => {
        await (kind === 'merge' ? merge(repoId, revision) : rebase(repoId, revision));
      });
    });
  };

  /** Why merging or rebasing onto `revision` is not possible, or null. */
  const blocker = (isCurrent: boolean): string | null => {
    if (!hasWorkingTree) {
      return 'The repository has no working tree.';
    }
    if (summary === undefined) {
      return 'Loading…';
    }
    if (summary.operation !== null) {
      return 'Another operation is in progress.';
    }
    if (branch === null) {
      return 'Check out a branch first.';
    }
    return isCurrent ? 'The current branch already points here.' : null;
  };

  const dialogs: ReactNode = (
    <>
      {start !== null && (
        <ConfirmDialog
          title={
            start.kind === 'merge'
              ? `Merge ${start.label} into ${start.branch}?`
              : `Rebase ${start.branch} onto ${start.label}?`
          }
          confirmLabel={start.kind === 'merge' ? 'Merge' : 'Rebase'}
          onCancel={closed}
          onConfirm={() => {
            const chosen = start;
            closed();
            run(chosen);
          }}
        >
          <p className="text-muted">
            {start.kind === 'merge'
              ? 'The branch moves forward, or gets a merge commit. Conflicts stop the merge for you to resolve in Changes.'
              : `The commits of ${start.branch} are applied again on top of ${start.label} and get new ids. Conflicts stop the rebase for you to resolve in Changes.`}
          </p>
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
    /**
     * Menu actions that merge `revision` (a commit id or full ref name, described as `label`) into the current
     * branch, or rebase the current branch onto it. `isCurrent` marks the current branch or its commit.
     */
    menuActions: (revision: string, label: string, isCurrent = false): MenuAction[] => {
      const reason = runner.pending ? 'Another change is running.' : blocker(isCurrent);
      const disabled = reason === null ? {} : { disabled: true, title: reason };
      const current = branch ?? 'the current branch';
      return [
        {
          label: `Merge ${label} into ${current}…`,
          ...disabled,
          onSelect: () => {
            if (branch !== null) {
              setStart({ kind: 'merge', revision, label, branch });
            }
          },
        },
        {
          label: `Rebase ${current} onto ${label}…`,
          ...disabled,
          onSelect: () => {
            if (branch !== null) {
              setStart({ kind: 'rebase', revision, label, branch });
            }
          },
        },
      ];
    },
  };
}
