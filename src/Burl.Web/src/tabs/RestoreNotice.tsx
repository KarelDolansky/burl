import { useSkippedTabs, useTabSession } from './useTabSession';

/** Lists the tabs of the last session that could not be opened again, until dismissed. */
export function RestoreNotice() {
  const session = useTabSession();
  const skipped = useSkippedTabs();
  if (skipped.length === 0) {
    return null;
  }

  return (
    <div
      role="status"
      className="flex items-start gap-2 border-b border-border bg-mod-bg px-pad py-1 text-small"
    >
      <div className="flex min-w-0 flex-1 flex-col gap-0.5">
        <p>
          {skipped.length === 1
            ? 'A tab from the last session could not be reopened:'
            : `${String(skipped.length)} tabs from the last session could not be reopened:`}
        </p>
        <ul className="flex flex-col">
          {skipped.map((tab) => (
            <li key={tab.path} className="truncate">
              <span className="font-mono">{tab.path}</span> <span className="text-muted">({tab.reason})</span>
            </li>
          ))}
        </ul>
      </div>
      <button
        type="button"
        className="h-6 rounded-ui border border-border bg-panel-2 px-2 hover:bg-hover"
        onClick={() => {
          session.setSkipped([]);
        }}
      >
        Dismiss
      </button>
    </div>
  );
}
