import { ErrorMessage } from './ErrorMessage';

/** A failure above a pane, shown until it is dismissed. */
export function DismissibleError({ error, onDismiss }: { error: Error; onDismiss: () => void }) {
  return (
    <div className="flex items-start gap-2 border-b border-border p-pad">
      <div className="flex-1">
        <ErrorMessage error={error} />
      </div>
      <button
        type="button"
        className="rounded-ui border border-border px-2 text-small hover:bg-hover"
        onClick={onDismiss}
      >
        Dismiss
      </button>
    </div>
  );
}
