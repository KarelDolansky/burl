import { useState } from 'react';
import { Link } from 'react-router';
import { abortOperation, continueOperation, skipCommit, type SeenOperation } from '../api/operations';
import type { StatusEntry } from '../api/repositories';
import { useRepositoryAccess } from '../app/repositoryAccess';
import { useRepositoryState } from '../app/useRepositoryState';
import { useWriteRunner } from '../app/useWriteRunner';
import { oversizedOf, type Oversized } from '../changes/oversized';
import { TooLargeToCopy } from '../changes/TooLargeToCopy';
import { WriteTrustDialog } from '../changes/WriteTrustDialog';
import { useWorkingTreeGuard } from '../edit/useWorkingTreeGuard';
import { ConfirmDialog } from '../ui/ConfirmDialog';
import { ErrorMessage } from '../ui/ErrorMessage';
import { onSingleClick } from '../ui/singleClick';
import { visibleText } from '../ui/visibleText';
import {
  abortKeepsCommits,
  operationNames,
  useOperation,
  waitsToContinue,
  type CurrentOperation,
} from './useOperation';

const buttonClass = 'rounded-ui border border-border px-2 text-small hover:bg-hover disabled:text-muted';

function short(commit: string | null | undefined): string {
  return commit === null || commit === undefined ? '…' : commit.slice(0, 7);
}

function commits(count: number): string {
  return `${String(count)} ${count === 1 ? 'commit' : 'commits'}`;
}

/** The commit being applied and how many follow it, or how many are left once it is made. */
function describeSequence(verb: string, operation: CurrentOperation): string {
  const remaining = operation.details?.remaining ?? 0;
  if (waitsToContinue(operation)) {
    return `${verb}: ${commits(remaining)} left.`;
  }
  const more =
    remaining > 0 ? `, then ${String(remaining)} more ${remaining === 1 ? 'commit' : 'commits'}` : '';
  return `${verb} ${short(operation.details?.incoming)}${more}.`;
}

function describe(operation: CurrentOperation): string {
  const details = operation.details;
  switch (operation.kind) {
    case 'Merge':
      return `Merging ${short(details?.incoming)}.`;
    case 'CherryPick':
      return describeSequence('Cherry-picking', operation);
    case 'Revert':
      return describeSequence('Reverting', operation);
    case 'Rebase':
      break;
  }
  const step =
    details?.step !== null && details?.step !== undefined && details.total !== null
      ? ` – commit ${String(details.step)} of ${String(details.total)}`
      : '';
  return `Rebasing ${details?.branch ?? 'HEAD'} onto ${short(details?.onto)}${step}.`;
}

function filesHaveConflicts(count: number): string {
  return `${String(count)} ${count === 1 ? 'file has' : 'files have'} conflicts`;
}

/** A step the user is asked about, with the operation as it was then. */
interface Step {
  kind: 'skip' | 'abort';
  seen: SeenOperation;
}

/** A step whose files are too large to copy; the user may take it without undo. */
interface OversizedStep extends Oversized {
  step: Step;
}

function isSame(one: SeenOperation, other: SeenOperation): boolean {
  return one.operation === other.operation && one.stoppedAt === other.stoppedAt;
}

const namedFiles = 5;

/**
 * What skipping or aborting takes away. git sets every tracked file back in a rebase, also those without a conflict; a
 * merge, cherry-pick and revert leave the changes of other files alone.
 */
function losses(operation: CurrentOperation, entries: readonly StatusEntry[]): string {
  const others =
    operation.kind === 'Rebase'
      ? entries.filter(
          ({ kind, worktree = 'Unmodified' }) =>
            (kind === 'Changed' || kind === 'RenamedOrCopied') && worktree !== 'Unmodified',
        )
      : [];
  const undo =
    'Burl keeps a copy of the replaced files: the command “Restore discarded changes…” puts them back.';
  if (others.length === 0) {
    return `Conflicts resolved so far are taken back. ${undo}`;
  }
  const names = others.slice(0, namedFiles).map(({ path }) => visibleText(path));
  const more = others.length - names.length;
  return `Conflicts resolved so far are taken back, and so are your uncommitted changes of ${names.join(', ')}${more > 0 ? ` and ${String(more)} more ${more === 1 ? 'file' : 'files'}` : ''}. ${undo}`;
}

function ChangesLink({ repoId }: { repoId: string }) {
  return (
    <Link to={`/repo/${repoId}/changes`} className="text-accent underline">
      Changes
    </Link>
  );
}

/** Conflicts of stashed changes: git also applies those by itself, after a merge or rebase with `autoStash`. */
function StashConflicts({
  repoId,
  conflicts,
  access,
}: {
  repoId: string;
  conflicts: number;
  access: string | null;
}) {
  return (
    <div role="status" aria-label="Conflicts" className="border-b border-border bg-panel-2 p-pad">
      <span className="font-semibold">{filesHaveConflicts(conflicts)}.</span>{' '}
      <span className="text-muted">
        {access ??
          'Changes that were put aside do not fit the current files: resolve the conflicts in Changes, then mark them as resolved. If they came from a stash, it is kept in Stashes.'}{' '}
        <ChangesLink repoId={repoId} />
      </span>
    </div>
  );
}

/**
 * Shown while an operation is in progress: what it does, how many conflicts are left, and its actions. A merge,
 * cherry-pick or revert ends with a commit in Changes or with Abort; one of several commits then continues with the next
 * one. A rebase continues once the conflicts are staged, skips the commit it stopped at, or aborts. Skip and Abort ask first.
 * Conflicts without an operation are named too, because nothing else says so outside Changes.
 */
export function OperationBanner({ repoId }: { repoId: string }) {
  const { status, operation, error } = useOperation(repoId);
  const runner = useWriteRunner<'operation'>(repoId, 'operation-banner');
  const workingTree = useWorkingTreeGuard(repoId);
  const [asked, setAsked] = useState<Step | null>(null);
  const [oversized, setOversized] = useRepositoryState<OversizedStep | null>(
    repoId,
    'operation.oversized',
    null,
  );
  const { writable, server } = useRepositoryAccess();

  if (status === undefined) {
    return null;
  }
  if (operation === null && asked !== null) {
    setAsked(null);
  }

  const conflicts = status.changes.conflicted;
  const readOnly = writable ? null : `Burl only reads repositories on ${server ?? 'a server'}.`;
  if (operation === null) {
    return status.operation === null && conflicts > 0 ? (
      <StashConflicts repoId={repoId} conflicts={conflicts} access={readOnly} />
    ) : null;
  }

  const name = operationNames[operation.kind];
  const waiting = waitsToContinue(operation);
  const keepsCommits = abortKeepsCommits(operation, status.branch.commit);
  const isLoading = operation.details === undefined && error === null;
  const seen: SeenOperation = {
    operation: operation.kind,
    stoppedAt: operation.details?.stoppedAt ?? operation.details?.incoming ?? null,
  };
  const canContinue = operation.kind === 'Rebase' || waiting;
  const canSkip = operation.kind === 'Rebase' || (!waiting && (operation.details?.remaining ?? 0) > 0);
  const run = (action: string, write: () => Promise<unknown>) => {
    workingTree.guard(action, () => {
      runner.perform('operation', async () => {
        await write();
      });
    });
  };
  const runStep = (step: Step, withoutBackup = false) => {
    run(step.kind === 'skip' ? 'Skip the commit' : 'Abort', async () => {
      try {
        await (step.kind === 'skip' ? skipCommit : abortOperation)(repoId, step.seen, withoutBackup);
      } catch (error) {
        const size = oversizedOf(error);
        if (size === null) {
          throw error;
        }
        setOversized({ ...size, step });
      }
    });
  };
  const conflictText =
    readOnly !== null
      ? `${filesHaveConflicts(conflicts)}. ${readOnly}`
      : conflicts === 0
        ? operation.kind === 'Rebase'
          ? 'No conflicts are left.'
          : waiting
            ? `The last one is ${keepsCommits ? 'committed' : 'left out'}: continue with the next one.`
            : operation.kind !== 'Merge' && status.changes.staged === 0
              ? `No conflicts are left and nothing is staged: stage changes${canSkip ? ', skip the commit' : ''} or abort the ${name}.`
              : `No conflicts are left: commit the ${name} in Changes.`
        : `${filesHaveConflicts(conflicts)}: resolve them in Changes, then mark them as resolved.`;

  return (
    <div role="status" aria-label="Operation in progress" className="border-b border-border bg-panel-2 p-pad">
      <div className="flex flex-wrap items-center gap-2">
        <span className="font-semibold">{describe(operation)}</span>
        <span className="flex-1 text-muted">
          {conflictText} <ChangesLink repoId={repoId} />
        </span>
        {writable && canContinue && (
          <button
            type="button"
            className={buttonClass}
            disabled={isLoading || runner.pending || conflicts > 0}
            title={conflicts > 0 ? 'Mark the conflicts as resolved first.' : undefined}
            onClick={onSingleClick(() => {
              run(`Continue the ${name}`, () => continueOperation(repoId, seen));
            })}
          >
            Continue
          </button>
        )}
        {writable && canSkip && (
          <button
            type="button"
            className={buttonClass}
            disabled={isLoading || runner.pending}
            title={`Leave out the commit the ${name} stopped at`}
            onClick={() => {
              setAsked({ kind: 'skip', seen });
            }}
          >
            Skip commit
          </button>
        )}
        {writable && (
          <button
            type="button"
            className={buttonClass}
            disabled={isLoading || runner.pending}
            onClick={() => {
              setAsked({ kind: 'abort', seen });
            }}
          >
            Abort {name}
          </button>
        )}
      </div>
      {operation.kind === 'Rebase' && seen.stoppedAt !== null && (
        <p className="text-small text-muted">Stopped at {short(seen.stoppedAt)}.</p>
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
      {asked?.kind === 'skip' && (
        <ConfirmDialog
          title={`Leave out commit ${short(asked.seen.stoppedAt)}?`}
          confirmLabel="Skip commit"
          destructive
          onCancel={() => {
            setAsked(null);
          }}
          onConfirm={() => {
            setAsked(null);
            runStep(asked);
          }}
        >
          <p className="text-muted">
            The {name} goes on without its changes. {losses(operation, status.entries)}
          </p>
        </ConfirmDialog>
      )}
      {asked?.kind === 'abort' && (
        <ConfirmDialog
          title={`Abort the ${operationNames[asked.seen.operation]}?`}
          confirmLabel="Abort"
          destructive
          onCancel={() => {
            setAsked(null);
          }}
          onConfirm={() => {
            setAsked(null);
            runStep(asked);
          }}
        >
          <p className="text-muted">
            {keepsCommits
              ? 'The commits made so far stay on the branch; the remaining ones are not applied.'
              : `The branch, the index and the working tree go back to how they were before it started. ${losses(operation, status.entries)}`}
          </p>
        </ConfirmDialog>
      )}
      {oversized !== null && isSame(oversized.step.seen, seen) && (
        <ConfirmDialog
          title={oversized.step.kind === 'skip' ? 'Skip without undo?' : 'Abort without undo?'}
          confirmLabel={oversized.step.kind === 'skip' ? 'Skip without undo' : 'Abort without undo'}
          destructive
          onCancel={() => {
            setOversized(null);
          }}
          onConfirm={() => {
            setOversized(null);
            runStep(oversized.step, true);
          }}
        >
          <TooLargeToCopy size={oversized} />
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
