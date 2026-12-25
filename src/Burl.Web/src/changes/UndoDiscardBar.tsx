import type { LastDiscard } from './useWorkingTreeWrites';

const buttonClass = 'rounded-ui border border-border px-2 text-small hover:bg-hover disabled:opacity-60';

function describe({ paths, cause }: LastDiscard): string {
  const files = `${String(paths.length)} ${paths.length === 1 ? 'file' : 'files'}`;
  return cause === 'Discard' ? `Discarded the changes of ${files}.` : `Replaced ${files} with one side.`;
}

/** Offers to undo the last discard until it is undone, dismissed or replaced by the next discard. */
export function UndoDiscardBar({
  last,
  pending,
  onUndo,
  onDismiss,
}: {
  last: LastDiscard;
  pending: boolean;
  onUndo: () => void;
  onDismiss: () => void;
}) {
  return (
    <div
      role="status"
      className="flex shrink-0 items-center gap-2 border-t border-border bg-select px-pad py-1 text-small"
    >
      <span className="min-w-0 flex-1 truncate">{describe(last)}</span>
      <button type="button" className={buttonClass} disabled={pending} onClick={onUndo}>
        Undo
      </button>
      <button type="button" className={buttonClass} disabled={pending} onClick={onDismiss}>
        Dismiss
      </button>
    </div>
  );
}
