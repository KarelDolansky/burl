import { useQuery } from '@tanstack/react-query';
import { useEffect, useRef } from 'react';
import { fetchDiscards, type UndoableDiscard } from '../api/changes';
import { queryKeys } from '../api/queryKeys';
import { absoluteTime, relativeTime } from '../history/relativeTime';
import { DismissibleError } from '../ui/DismissibleError';
import { ErrorMessage } from '../ui/ErrorMessage';
import { Modal } from '../ui/Modal';
import { useNow } from '../ui/useNow';

const causes: Record<UndoableDiscard['cause'], string> = {
  Discard: 'discarded',
  TakeSide: 'replaced with one side of a conflict',
  SkipCommit: 'replaced when a commit was skipped',
  Abort: 'replaced when an operation was aborted',
};

const buttonClass =
  'h-6 shrink-0 rounded-ui border border-border px-2 text-small hover:bg-hover disabled:opacity-60';

function DiscardRow({
  discard,
  now,
  pending,
  onRestore,
}: {
  discard: UndoableDiscard;
  now: Date;
  pending: boolean;
  onRestore: () => void;
}) {
  const { paths } = discard;
  const created = new Date(discard.created);
  return (
    <li
      aria-label={paths[0]}
      className="flex items-center gap-2 border-b border-border px-1 py-1.5 last:border-b-0"
    >
      <div className="min-w-0 flex-1" title={paths.join('\n')}>
        <div className="flex items-baseline gap-2">
          <span className="truncate font-mono text-small">{paths[0]}</span>
          {paths.length > 1 && (
            <span className="shrink-0 text-small text-muted">
              and {paths.length - 1} {paths.length === 2 ? 'other file' : 'other files'}
            </span>
          )}
        </div>
        <div className="text-small text-muted" title={absoluteTime(created)}>
          {relativeTime(created, now)}, {causes[discard.cause]}
        </div>
      </div>
      <button type="button" className={buttonClass} disabled={pending} onClick={onRestore}>
        Restore
      </button>
    </li>
  );
}

/** Lists the discards whose copies are still kept, and what operations replaced, to put their files back. */
export function DiscardedChangesDialog({
  repoId,
  pending,
  failure,
  onDismissFailure,
  onRestore,
  onClose,
}: {
  repoId: string;
  pending: boolean;
  failure: Error | null;
  onDismissFailure: () => void;
  onRestore: (backupId: string) => void;
  onClose: () => void;
}) {
  const closeButton = useRef<HTMLButtonElement>(null);
  const discards = useQuery({
    queryKey: queryKeys.discards(repoId),
    queryFn: ({ signal }) => fetchDiscards(repoId, signal),
    staleTime: 0,
  });
  const now = useNow();

  useEffect(() => {
    closeButton.current?.focus();
  }, []);

  return (
    <Modal width="w-[640px]" labelledBy="discarded-changes-title" onDismiss={onClose}>
      <h2 id="discarded-changes-title" className="font-semibold">
        Discarded changes
      </h2>
      <p className="text-small text-muted">
        Burl keeps a copy of files that were discarded, or replaced by an abort, a skipped commit or one side
        of a conflict, for 7 days, or until newer copies need the space. Restoring puts them back unless one
        of them changed since.
      </p>
      {failure !== null && <DismissibleError error={failure} onDismiss={onDismissFailure} />}
      {discards.error !== null ? (
        <ErrorMessage error={discards.error} />
      ) : discards.data === undefined ? (
        <p className="py-4 text-center text-muted">Loading…</p>
      ) : discards.data.length === 0 ? (
        <p className="py-4 text-center text-muted">There are no discarded changes to restore.</p>
      ) : (
        <ul className="max-h-[50vh] overflow-y-auto rounded-ui border border-border bg-bg px-1">
          {discards.data.map((discard) => (
            <DiscardRow
              key={discard.backupId}
              discard={discard}
              now={now}
              pending={pending}
              onRestore={() => {
                onRestore(discard.backupId);
              }}
            />
          ))}
        </ul>
      )}
      <div className="mt-2 flex justify-end">
        <button
          ref={closeButton}
          type="button"
          className="h-7 rounded-ui border border-border px-3 hover:bg-hover"
          onClick={onClose}
        >
          Close
        </button>
      </div>
    </Modal>
  );
}
