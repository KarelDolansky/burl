import { useState, type ReactNode } from 'react';
import { UnreadableRemoteBranch } from '../app/UnreadableRemoteBranch';
import { useKeepsReflog } from '../app/useKeepsReflog';
import { WriteTrustDialog } from '../changes/WriteTrustDialog';
import { useWorkingTreeGuard } from '../edit/useWorkingTreeGuard';
import { ConfirmDialog } from '../ui/ConfirmDialog';
import { BranchNameDialog } from './BranchNameDialog';
import { LeftCommitsDialog } from './LeftCommitsDialog';
import { ResetDialog } from './ResetDialog';
import { TagDialog } from './TagDialog';
import { useBranchWrites, type LeftCommits } from './useBranchWrites';

type BranchDialog =
  | { kind: 'create'; startPoint: string; from: string; name: string }
  | { kind: 'keep'; left: LeftCommits }
  | { kind: 'rename'; branch: string }
  | { kind: 'delete'; branch: string }
  | { kind: 'reset'; branch: string | null; head: string; target: string; label: string }
  | { kind: 'create-tag'; commit: string; from: string }
  | { kind: 'delete-tag'; tag: string; commit: string };

/**
 * Branch actions with their dialogs, for any view: create (with "switch to it"), switch, check out a commit without a
 * branch, rename, reset, tag and delete (asking again for an unmerged branch or pushed commits). Changing the working tree first saves or drops
 * unsaved edits; a refusal for trust asks to trust the repository. Render `dialogs` in the view; `onDone` gets the
 * focus back after a dialog closes. A place shown beside a view has its own `name`, so each shows its own failures.
 */
export function useBranchActions(
  repoId: string,
  hasWorkingTree: boolean,
  onDone: () => void,
  name = 'branches',
) {
  const writes = useBranchWrites(repoId, name);
  const [dialog, setDialog] = useState<BranchDialog | null>(null);
  const workingTree = useWorkingTreeGuard(repoId, onDone);
  const changeWorkingTree = workingTree.guard;
  const keepsReflog = useKeepsReflog(repoId);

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
      {dialog?.kind === 'keep' && (
        <BranchNameDialog
          title="Keep the commits on a branch"
          detail={`From ${dialog.left.commit.slice(0, 7)}; then the switch goes on.`}
          initialName=""
          submitLabel="Create"
          offerSwitch={false}
          onCancel={dialogClosed}
          onSubmit={(name) => {
            const { left } = dialog;
            dialogClosed();
            writes.keep(left, name);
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
            writes.remove(branch, null);
          }}
        >
          <p className="text-muted">
            The branch is deleted; its commits stay where other branches or tags reach them.
          </p>
        </ConfirmDialog>
      )}
      {dialog?.kind === 'reset' && (
        <ResetDialog
          branch={dialog.branch}
          label={dialog.label}
          keepsReflog={keepsReflog}
          onCancel={dialogClosed}
          onConfirm={(mode) => {
            const { branch, head, target, label } = dialog;
            dialogClosed();
            const reset = () => {
              writes.reset({ branch, head, target, mode }, false);
            };
            if (mode === 'Drop') {
              changeWorkingTree(`Reset to ${label}`, reset);
            } else {
              reset();
            }
          }}
        />
      )}
      {dialog?.kind === 'create-tag' && (
        <TagDialog
          detail={`On ${dialog.from}`}
          onCancel={dialogClosed}
          onSubmit={(tag, message) => {
            const { commit } = dialog;
            dialogClosed();
            writes.createTag(tag, commit, message);
          }}
        />
      )}
      {dialog?.kind === 'delete-tag' && (
        <ConfirmDialog
          title={`Delete the tag ${dialog.tag}?`}
          confirmLabel="Delete"
          destructive
          onCancel={dialogClosed}
          onConfirm={() => {
            const { tag, commit } = dialog;
            dialogClosed();
            writes.deleteTag(tag, commit);
          }}
        >
          <p className="text-muted">
            The tag is deleted here; when it was pushed, it stays on the remote. Its commit stays where
            branches or other tags reach it.
          </p>
        </ConfirmDialog>
      )}
      {writes.leftCommits !== null && (
        <LeftCommitsDialog
          left={writes.leftCommits}
          keepsReflog={keepsReflog}
          onCancel={() => {
            writes.dismissLeftCommits();
            onDone();
          }}
          onKeep={() => {
            const { leftCommits } = writes;
            writes.dismissLeftCommits();
            if (leftCommits !== null) {
              setDialog({ kind: 'keep', left: leftCommits });
            }
          }}
          onLeave={() => {
            if (writes.leftCommits !== null) {
              writes.leave(writes.leftCommits);
            }
            onDone();
          }}
        />
      )}
      {writes.publishedReset !== null && (
        <ConfirmDialog
          title={
            writes.publishedReset.isUnreadable
              ? 'Take commits off the branch that may be pushed?'
              : 'Take pushed commits off the branch?'
          }
          confirmLabel="Reset anyway"
          destructive
          onCancel={() => {
            writes.dismissPublishedReset();
            onDone();
          }}
          onConfirm={() => {
            if (writes.publishedReset !== null) {
              writes.reset(writes.publishedReset, true);
            }
            onDone();
          }}
        >
          {writes.publishedReset.isUnreadable ? (
            <UnreadableRemoteBranch name={writes.publishedReset.remoteBranch} />
          ) : (
            <>
              <p>
                Commits that would leave the branch are already on{' '}
                <span className="font-mono">{writes.publishedReset.remoteBranch}</span>, so others may have
                them.
              </p>
              <p className="text-muted">
                The two branches diverge once you commit again, and only a forced push removes the commits
                there.
              </p>
            </>
          )}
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
            const { unmerged } = writes;
            writes.dismissUnmerged();
            if (unmerged !== null) {
              writes.remove(unmerged.branch, unmerged.commit);
            }
            onDone();
          }}
        >
          <p>
            Its commits are merged neither into the current branch nor into its upstream. A new branch at its
            last commit, {writes.unmerged.commit.slice(0, 7)}, brings them back for a limited time, until git
            removes them.
          </p>
        </ConfirmDialog>
      )}
      {workingTree.dialog}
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
    /** Creates the local branch `name` tracking a remote branch (a full ref name) and switches to it. */
    checkOutRemote: (remoteBranch: string, name: string) => {
      changeWorkingTree(`Switch to ${name}`, () => {
        writes.create(name, remoteBranch, true);
      });
    },
    /** Checks out a commit without a branch; `label` names it (a tag or a short id). */
    detach: (commit: string, label: string) => {
      changeWorkingTree(`Check out ${label}`, () => {
        writes.detach(commit);
      });
    },
    /** Asks how to move the current branch (null: a detached HEAD) from `head` to `target`, described as `label`. */
    reset: (branch: string | null, head: string, target: string, label: string) => {
      setDialog({ kind: 'reset', branch, head, target, label });
    },
    /** Asks for the name of a tag for `commit`, described as `from`. */
    createTag: (commit: string, from: string) => {
      setDialog({ kind: 'create-tag', commit, from });
    },
    /** Asks before deleting a tag seen at `commit`. */
    deleteTag: (tag: string, commit: string) => {
      setDialog({ kind: 'delete-tag', tag, commit });
    },
    rename: (branch: string) => {
      setDialog({ kind: 'rename', branch });
    },
    remove: (branch: string) => {
      setDialog({ kind: 'delete', branch });
    },
  };
}
