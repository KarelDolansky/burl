import type { WatchFailure } from '../api/events';

function cause(failure: WatchFailure): string {
  const limit = failure.currentLimit === null ? '' : ` (${String(failure.currentLimit)})`;
  switch (failure.kind) {
    case 'WatchLimit':
      return `the system's limit of watched folders${limit} is reached`;
    case 'InstanceLimit':
      return `the system's limit of file watchers${limit} is reached`;
    default:
      return failure.message;
  }
}

/** Explains that live updates are off and, for a Linux inotify limit, how to raise it (4.5). */
export function WatchNotice({ failure }: { failure: WatchFailure }) {
  return (
    <div
      role="status"
      className="flex flex-col gap-1 border-b border-border bg-mod-bg px-pad py-1 text-small"
    >
      <p>Live updates are off: {cause(failure)}. Burl refreshes when the window regains focus.</p>
      {failure.command !== null && (
        <>
          <p>To raise the limit, run this. Live updates then start again on their own.</p>
          <pre className="overflow-x-auto font-mono select-all">{failure.command}</pre>
        </>
      )}
      {failure.persistentCommand !== null && (
        <>
          <p>To keep it after a restart:</p>
          <pre className="overflow-x-auto font-mono select-all">{failure.persistentCommand}</pre>
        </>
      )}
    </div>
  );
}
