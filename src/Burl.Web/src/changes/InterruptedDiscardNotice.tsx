import type { UndoableDiscard } from '../api/changes';
import { useRepositoryState } from '../app/useRepositoryState';
import { useDiscards } from './useDiscards';

const buttonClass = 'shrink-0 rounded-ui border border-border bg-bg px-2 hover:bg-hover';

const interruptedDiscards: Record<UndoableDiscard['cause'], string> = {
  Discard: 'while changes were being discarded',
  TakeSide: 'while conflicted files were being replaced with one side',
  SkipCommit: 'while a commit was being skipped',
  Abort: 'while an operation was being aborted',
};

/**
 * Says that Burl or the computer stopped in the middle of a discard, abort, skip or undo, and that the files it took away can
 * be restored: nothing else would lead to their copies.
 */
export function InterruptedDiscardNotice({ repoId, onShow }: { repoId: string; onShow: () => void }) {
  const discards = useDiscards(repoId);
  const [dismissed, setDismissed] = useRepositoryState<string | null>(
    repoId,
    'changes.dismissed-interruption',
    null,
  );
  const interrupted = discards.data?.find((discard) => discard.interrupted !== null);
  if (interrupted === undefined || interrupted.backupId === dismissed) {
    return null;
  }

  const count = interrupted.paths.length;
  return (
    <section
      aria-label="Interrupted discard"
      className="flex shrink-0 items-start gap-2 border-b border-border bg-panel-2 px-pad py-1 text-small"
    >
      <p className="min-w-0 flex-1">
        Burl or the computer stopped{' '}
        {interrupted.interrupted === 'Undo'
          ? 'while files were being restored'
          : interruptedDiscards[interrupted.cause]}
        . {count === 1 ? 'One file is' : `${String(count)} files are`} not as before, but Burl kept a copy.
      </p>
      <button type="button" className={buttonClass} onClick={onShow}>
        Restore…
      </button>
      <button
        type="button"
        className={buttonClass}
        onClick={() => {
          setDismissed(interrupted.backupId);
        }}
      >
        Dismiss
      </button>
    </section>
  );
}
