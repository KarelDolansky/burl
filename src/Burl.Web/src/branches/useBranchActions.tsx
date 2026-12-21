import { useState, type ReactNode } from 'react';
import { WriteTrustDialog } from '../changes/WriteTrustDialog';
import { UnsavedChangesDialog } from '../edit/UnsavedChangesDialog';
import { useDirtyPaths } from '../edit/useEditBuffers';
import { ConfirmDialog } from '../ui/ConfirmDialog';
import { BranchNameDialog } from './BranchNameDialog';
import { useBranchWrites } from './useBranchWrites';

type BranchDialog =
  | { kind: 'create'; startPoint: string; from: string; name: string }
  | { kind: 'rename'; branch: string }
  | { kind: 'delete'; branch: string };

/**
 * Branch actions with their dialogs, for any view: create (with "switch to it"), switch, check out a commit without a
 * branch, rename and delete (asking again for an unmerged branch). Changing the working tree first saves or drops
 * unsaved edits; a refusal for trust asks to trust the repository. Render `dialogs` in the view; `onDone` gets the
 * focus back after a dialog closes.
 */
export function useBranchActions(repoId: string, hasWorkingTree: boolean, onDone: () => void) {
  const writes = useBranchWrites(repoId);
  const dirtyPaths = useDirtyPaths(repoId);
  const [dialog, setDialog] = useState<BranchDialog | null>(null);
  const [unsavedBefore, setUnsavedBefore] = useState<{ action: string; proceed: () => void } | null>(null);

  const changeWorkingTree = (action: string, proceed: () => void) => {
    if (dirtyPaths.size > 0) {
      setUnsavedBefore({ action, proceed });
    } else {
      proceed();
    }
  };

  const dialogClosed = () => {
    setDialog(null);
    onDone();
  };

  const dialogs: ReactNode = (
    <>
      {dialog?.kind === 'create' && (
        <BranchNameDialog
          title="New branch"
          detail={`From ${dialog.from}`}
          initialName={dialog.name}
          submitLabel="Create"
          offerSwitch={hasWorkingTree}
          onCancel={dialogClosed}
          onSubmit={(name, switchTo) => {
            const { startPoint } = dialog;
            dialogClosed();
            if (switchTo) {
              changeWorkingTree(`Switch to ${name}`, () => {
                writes.create(name, startPoint, true);
              });
            } else {
              writes.create(name, startPoint, false);
            }
          }}
        />
      )}
      {dialog?.kind === 'rename' && (
        <BranchNameDialog
          title={`Rename ${dialog.branch}`}
          detail="Its upstream and history move with it."
          initialName={dialog.branch}
          submitLabel="Rename"
          offerSwitch={false}
          onCancel={dialogClosed}
          onSubmit={(name) => {
            const { branch } = dialog;
            dialogClosed();
            if (name !== branch) {
              writes.rename(branch, name);
            }
          }}
        />
      )}
      {dialog?.kind === 'delete' && (
        <ConfirmDialog
          title={`Delete ${dialog.branch}?`}
          confirmLabel="Delete"
          destructive
          onCancel={dialogClosed}
          onConfirm={() => {
            const { branch } = dialog;
            dialogClosed();
            writes.remove(branch, false);
          }}
        >
          <p className="text-muted">
            The branch is deleted; its commits stay where other branches or tags reach them.
          </p>
        </ConfirmDialog>
      )}
      {writes.unmerged !== null && (
        <ConfirmDialog
          title={`${writes.unmerged.branch} is not merged`}
          confirmLabel="Delete anyway"
          destructive
          onCancel={() => {
            writes.dismissUnmerged();
            onDone();
          }}
          onConfirm={() => {
            const { branch } = writes.unmerged ?? { branch: '' };
            writes.dismissUnmerged();
            writes.remove(branch, true);
            onDone();
          }}
        >
          <p>
            Its commits are merged neither into the current branch nor into its upstream. Without the branch,
            only git&apos;s reflog still finds them, for a limited time.
          </p>
        </ConfirmDialog>
      )}
      {unsavedBefore !== null && (
        <UnsavedChangesDialog
          files={[...dirtyPaths].map((path) => ({ repoId, path, label: path }))}
          action={unsavedBefore.action}
          onCancel={() => {
            setUnsavedBefore(null);
            onDone();
          }}
          onProceed={() => {
            const { proceed } = unsavedBefore;
            setUnsavedBefore(null);
            proceed();
            onDone();
          }}
        />
      )}
      {writes.trustRequest !== null && (
        <WriteTrustDialog
          repoId={repoId}
          settings={writes.trustRequest.settings}
          onCancel={() => {
            writes.dismissTrustRequest();
            onDone();
          }}
          onTrusted={() => {
            const { retry } = writes.trustRequest ?? { retry: () => undefined };
            writes.dismissTrustRequest();
            retry();
            onDone();
          }}
        />
      )}
    </>
  );

  return {
    writes,
    dialogs,
    /** Asks for a name and creates a branch at `startPoint` (a commit id or full ref name), described as `from`. */
    create: (startPoint: string, from: string, name = '') => {
      setDialog({ kind: 'create', startPoint, from, name });
    },
    switchTo: (branch: string) => {
      changeWorkingTree(`Switch to ${branch}`, () => {
        writes.switchTo(branch);
      });
    },
    /** Checks out a commit without a branch; `label` names it (a tag or a short id). */
    detach: (commit: string, label: string) => {
      changeWorkingTree(`Check out ${label}`, () => {
        writes.detach(commit);
      });
    },
    rename: (branch: string) => {
      setDialog({ kind: 'rename', branch });
    },
    remove: (branch: string) => {
      setDialog({ kind: 'delete', branch });
    },
  };
}
