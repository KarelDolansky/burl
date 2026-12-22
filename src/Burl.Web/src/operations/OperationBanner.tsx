import { useState } from 'react';
import { Link } from 'react-router';
import { abortOperation, continueRebase, skipRebaseCommit } from '../api/operations';
import { useRepositoryAccess } from '../app/repositoryAccess';
import { useWriteRunner } from '../app/useWriteRunner';
import { WriteTrustDialog } from '../changes/WriteTrustDialog';
import { useWorkingTreeGuard } from '../edit/useWorkingTreeGuard';
import { ConfirmDialog } from '../ui/ConfirmDialog';
import { ErrorMessage } from '../ui/ErrorMessage';
import { useOperation, type CurrentOperation } from './useOperation';

const buttonClass = 'rounded-ui border border-border px-2 text-small hover:bg-hover disabled:text-muted';

function short(commit: string | null | undefined): string {
  return commit === null || commit === undefined ? '…' : commit.slice(0, 7);
}

function describe(operation: CurrentOperation): string {
  const details = operation.details;
  if (operation.kind === 'Merge') {
    return `Merging ${short(details?.mergeHead)}.`;
  }
  const step =
    details?.step !== null && details?.step !== undefined && details.total !== null
      ? ` – commit ${String(details.step)} of ${String(details.total)}`
      : '';
  return `Rebasing ${details?.branch ?? 'HEAD'} onto ${short(details?.onto)}${step}.`;
}

/**
 * Shown while a merge or rebase is in progress: what it does, how many conflicts are left, and its actions. A merge
 * ends with a commit in Changes or with Abort; a rebase continues once the conflicts are staged, skips the commit it
 * stopped at, or aborts. Abort asks first.
 */
export function OperationBanner({ repoId }: { repoId: string }) {
  const { summary, operation, error } = useOperation(repoId);
  const runner = useWriteRunner<'operation'>(repoId, 'operation-banner');
  const workingTree = useWorkingTreeGuard(repoId);
  const [confirmAbort, setConfirmAbort] = useState(false);
  const { writable, server } = useRepositoryAccess();

  if (operation === null || summary === undefined) {
    return null;
  }

  const conflicts = summary.changes.conflicted;
  const run = (action: string, write: () => Promise<unknown>) => {
    workingTree.guard(action, () => {
      runner.perform('operation', async () => {
        await write();
      });
    });
  };
  const conflictText = !writable
    ? `${String(conflicts)} ${conflicts === 1 ? 'file has' : 'files have'} conflicts. Burl only reads repositories on ${server ?? 'a server'}.`
    : conflicts === 0
      ? operation.kind === 'Merge'
        ? 'All conflicts are resolved: commit the merge in Changes.'
        : 'All conflicts are resolved.'
      : `${String(conflicts)} ${conflicts === 1 ? 'file has' : 'files have'} conflicts: resolve them in Changes, then mark them as resolved.`;

  return (
    <div role="status" aria-label="Operation in progress" className="border-b border-border bg-panel-2 p-pad">
      <div className="flex flex-wrap items-center gap-2">
        <span className="font-semibold">{describe(operation)}</span>
        <span className="flex-1 text-muted">
          {conflictText}{' '}
          <Link to={`/repo/${repoId}/changes`} className="text-accent underline">
            Changes
          </Link>
        </span>
        {writable && operation.kind === 'Rebase' && (
          <>
            <button
              type="button"
              className={buttonClass}
              disabled={runner.pending || conflicts > 0}
              title={conflicts > 0 ? 'Mark the conflicts as resolved first.' : undefined}
              onClick={() => {
                run('Continue the rebase', () => continueRebase(repoId));
              }}
            >
              Continue
            </button>
            <button
              type="button"
              className={buttonClass}
              disabled={runner.pending}
              title="Leave out the commit the rebase stopped at"
              onClick={() => {
                run('Skip the commit', () => skipRebaseCommit(repoId));
              }}
            >
              Skip commit
            </button>
          </>
        )}
        {writable && (
          <button
            type="button"
            className={buttonClass}
            disabled={runner.pending}
            onClick={() => {
              setConfirmAbort(true);
            }}
          >
            Abort {operation.kind === 'Merge' ? 'merge' : 'rebase'}
          </button>
        )}
      </div>
      {operation.kind === 'Rebase' &&
        operation.details?.stoppedAt !== null &&
        operation.details?.stoppedAt !== undefined && (
          <p className="text-small text-muted">Stopped at {short(operation.details.stoppedAt)}.</p>
        )}
      {error !== null && <ErrorMessage error={error} />}
      {runner.failure !== null && (
        <div className="mt-1 flex items-start gap-2">
          <div className="flex-1">
            <ErrorMessage error={runner.failure.error} />
          </div>
          <button type="button" className={buttonClass} onClick={runner.dismissFailure}>
            Dismiss
          </button>
        </div>
      )}
      {confirmAbort && (
        <ConfirmDialog
          title={`Abort the ${operation.kind === 'Merge' ? 'merge' : 'rebase'}?`}
          confirmLabel="Abort"
          destructive
          onCancel={() => {
            setConfirmAbort(false);
          }}
          onConfirm={() => {
            setConfirmAbort(false);
            run('Abort', () => abortOperation(repoId));
          }}
        >
          <p className="text-muted">
            The branch, the index and the working tree go back to how they were before it started; conflicts
            resolved so far are lost.
          </p>
        </ConfirmDialog>
      )}
      {workingTree.dialog}
      {runner.trustRequest !== null && (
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
      )}
    </div>
  );
}
