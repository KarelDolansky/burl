const buttonClass = 'rounded-ui border border-border px-2 text-small hover:bg-hover disabled:opacity-60';

/** Offers to undo the last discard until it is undone, dismissed or replaced by the next discard. */
export function UndoDiscardBar({
  count,
  pending,
  onUndo,
  onDismiss,
}: {
  count: number;
  pending: boolean;
  onUndo: () => void;
  onDismiss: () => void;
}) {
  return (
    <div
      role="status"
      className="flex shrink-0 items-center gap-2 border-t border-border bg-select px-pad py-1 text-small"
    >
      <span className="min-w-0 flex-1 truncate">
        {count === 1
          ? 'Discarded the changes of 1 file.'
          : `Discarded the changes of ${String(count)} files.`}
      </span>
      <button type="button" className={buttonClass} disabled={pending} onClick={onUndo}>
        Undo
      </button>
      <button type="button" className={buttonClass} disabled={pending} onClick={onDismiss}>
        Dismiss
      </button>
    </div>
  );
}
