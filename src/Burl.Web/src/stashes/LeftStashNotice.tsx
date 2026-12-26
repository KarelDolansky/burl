import { keepLeftStash } from '../api/stashWrites';
import { useRepositoryAccess } from '../app/repositoryAccess';
import { useRepositoryStatus } from '../app/useRepositoryStatus';
import { useWriteRunner } from '../app/useWriteRunner';
import { WriteTrustDialog } from '../changes/WriteTrustDialog';
import { ErrorMessage } from '../ui/ErrorMessage';
import { onSingleClick } from '../ui/singleClick';

const buttonClass = 'rounded-ui border border-border px-2 text-small hover:bg-hover disabled:text-muted';

/**
 * Says that git put uncommitted changes aside for a merge and did not bring them back, for example because it was stopped:
 * no list of git shows them.
 */
export function LeftStashNotice({ repoId }: { repoId: string }) {
  const status = useRepositoryStatus(repoId);
  const runner = useWriteRunner<'stash'>(repoId, 'left-stash');
  const { writable } = useRepositoryAccess();
  const stash = status.data?.leftStash ?? null;
  if (stash === null) {
    return null;
  }

  return (
    <section
      aria-label="Changes put aside"
      className="flex shrink-0 flex-col gap-1 border-b border-border bg-panel-2 p-pad"
    >
      <div className="flex flex-wrap items-center gap-2">
        <p className="min-w-0 flex-1">
          <span className="font-semibold">Some of your changes are put aside.</span>{' '}
          <span className="text-muted">
            git did that for a merge and brings them back only after the next commit. Until then no list shows
            them, and git deletes them after two weeks.
          </span>
        </p>
        {writable && (
          <button
            type="button"
            className={buttonClass}
            disabled={runner.pending}
            onClick={onSingleClick(() => {
              runner.perform('stash', () => keepLeftStash(repoId, stash));
            })}
          >
            Add to Stashes
          </button>
        )}
      </div>
      {runner.failure !== null && (
        <div className="flex items-start gap-2">
          <div className="flex-1">
            <ErrorMessage error={runner.failure.error} />
          </div>
          <button type="button" className={buttonClass} onClick={runner.dismissFailure}>
            Dismiss
          </button>
        </div>
      )}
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
    </section>
  );
}
