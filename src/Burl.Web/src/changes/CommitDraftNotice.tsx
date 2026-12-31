import type { DraftFailure } from './commitDraftKeeper';

const buttonClass = 'rounded-ui border border-border px-1.5 py-0.5 hover:bg-hover';

/** Says that the commit message may not be there at the next start. Without the earlier one the user decides how to go on. */
export function CommitDraftNotice({
  failure,
  onRead,
  onStartNew,
}: {
  failure: DraftFailure;
  onRead: () => void;
  onStartNew: () => void;
}) {
  if (failure.kind === 'save') {
    return (
      <p role="status" className="shrink-0 bg-panel px-pad pb-pad text-small wrap-anywhere text-muted">
        The commit message is not saved for the next start of Burl: {failure.error.message}
      </p>
    );
  }
  return (
    <div
      role="alert"
      className="mt-auto flex shrink-0 flex-col gap-1 border-t border-border bg-panel p-pad text-small wrap-anywhere"
    >
      <p>The commit message that you were writing could not be read: {failure.error.message}</p>
      <div className="flex gap-1">
        <button type="button" className={buttonClass} onClick={onRead}>
          Try again
        </button>
        <button
          type="button"
          className={buttonClass}
          title="Replaces the message that could not be read"
          onClick={onStartNew}
        >
          Write a new message
        </button>
      </div>
    </div>
  );
}
