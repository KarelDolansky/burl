import { useMutation } from '@tanstack/react-query';
import { useState, type ReactNode } from 'react';
import { editHistory, fetchEditableHistory, type EditableHistory } from '../api/operations';
import { ApiError } from '../api/problem';
import { publishedOn, type PublishedOn } from '../app/publishedOn';
import { UnreadableRemoteBranch } from '../app/UnreadableRemoteBranch';
import { useKeepsReflog } from '../app/useKeepsReflog';
import { useWriteRunner } from '../app/useWriteRunner';
import { WriteTrustDialog } from '../changes/WriteTrustDialog';
import { useWorkingTreeGuard } from '../edit/useWorkingTreeGuard';
import { ConfirmDialog } from '../ui/ConfirmDialog';
import { editRows, editSteps, type HistoryEditRow } from './historyEdit';
import { HistoryEditDialog } from './HistoryEditDialog';

interface Edit {
  branch: string;
  history: EditableHistory;
  rows: readonly HistoryEditRow[];
}

/**
 * Edits the last commits of the current branch. The dialog stays until git made the edit or stopped, so a refusal, a
 * question about pushed commits, unsaved edits or trust does not lose what the user prepared. Render `dialogs`; `onDone`
 * gets the focus back.
 */
export function useHistoryEdit(repoId: string, onDone: () => void) {
  const runner = useWriteRunner<'history-edit'>(repoId, 'history-edit');
  const workingTree = useWorkingTreeGuard(repoId);
  const keepsReflog = useKeepsReflog(repoId);
  const [edit, setEdit] = useState<Edit | null>(null);
  const [published, setPublished] = useState<PublishedOn | null>(null);
  const load = useMutation({
    mutationFn: (start: { from: string; branch: string }) => fetchEditableHistory(repoId, start.from),
    onSuccess: (history, { branch }) => {
      runner.dismissFailure();
      setEdit({ branch, history, rows: editRows(history.commits) });
    },
  });

  const close = () => {
    runner.dismissFailure();
    setEdit(null);
    onDone();
  };

  const submit = ({ branch, history, rows }: Edit, evenIfPublished: boolean) => {
    runner.perform('history-edit', async () => {
      try {
        await editHistory(repoId, branch, history.head, editSteps(rows), evenIfPublished);
      } catch (error) {
        const remote = publishedOn(error);
        if (remote !== null) {
          setPublished(remote);
          return;
        }
        if (error instanceof ApiError && error.kind === 'operation-stopped') {
          setEdit(null);
        }
        throw error;
      }
      setEdit(null);
      onDone();
    });
  };

  const question: ReactNode =
    workingTree.dialog ??
    (runner.trustRequest !== null ? (
      <WriteTrustDialog
        repoId={repoId}
        settings={runner.trustRequest.settings}
        onCancel={runner.dismissTrustRequest}
        onTrusted={() => {
          const { retry } = runner.trustRequest ?? { retry: () => undefined };
          runner.dismissTrustRequest();
          retry();
        }}
      />
    ) : published !== null && edit !== null ? (
      <ConfirmDialog
        title={published.isUnreadable ? 'Rewrite commits that may be pushed?' : 'Rewrite pushed commits?'}
        confirmLabel="Rewrite anyway"
        destructive
        onCancel={() => {
          setPublished(null);
        }}
        onConfirm={() => {
          setPublished(null);
          submit(edit, true);
        }}
      >
        {published.isUnreadable ? (
          <UnreadableRemoteBranch name={published.remoteBranch} />
        ) : (
          <>
            <p>
              Commits that would change are already on{' '}
              <span className="font-mono">{published.remoteBranch}</span>, so others may have them.
            </p>
            <p className="text-muted">
              The two branches diverge, and only a forced push replaces the commits there.
            </p>
          </>
        )}
      </ConfirmDialog>
    ) : null);

  const dialogs: ReactNode =
    question ??
    (edit === null ? null : (
      <HistoryEditDialog
        branch={edit.branch}
        history={edit.history}
        rows={edit.rows}
        keepsReflog={keepsReflog}
        pending={runner.pending}
        error={runner.failure?.error ?? null}
        onChange={(rows) => {
          setEdit({ ...edit, rows });
        }}
        onSubmit={() => {
          workingTree.guard('Rewrite commits', () => {
            submit(edit, false);
          });
        }}
        onCancel={close}
      />
    ));

  return {
    dialogs,
    /** Why the commits could not be read, or why the edit stopped halfway. */
    failure: load.error ?? (edit === null ? (runner.failure?.error ?? null) : null),
    dismissFailure: () => {
      load.reset();
      runner.dismissFailure();
    },
    /** Opens the dialog for the commits of `branch`, the current one, back to `from`. */
    open: (branch: string, from: string) => {
      load.mutate({ branch, from });
    },
  };
}
