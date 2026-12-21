import { DismissibleError } from '../ui/DismissibleError';
import type { useStashActions } from './useStashActions';

/** The failure and the result notice of stash actions, above a pane. */
export function StashNotices({ actions }: { actions: ReturnType<typeof useStashActions> }) {
  return (
    <>
      {actions.failure !== null && (
        <DismissibleError error={actions.failure} onDismiss={actions.dismissFailure} />
      )}
      {actions.notice !== null && (
        <div role="status" className="flex items-center gap-2 border-b border-border bg-panel-2 p-pad">
          <span className="flex-1">{actions.notice}</span>
          <button
            type="button"
            className="rounded-ui border border-border px-2 text-small hover:bg-hover"
            onClick={actions.dismissNotice}
          >
            Dismiss
          </button>
        </div>
      )}
    </>
  );
}
