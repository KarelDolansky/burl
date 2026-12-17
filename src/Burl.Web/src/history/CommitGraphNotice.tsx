/** Suggests writing a commit-graph file when the first page was slow and the repository has none (4.10). */
export function CommitGraphNotice({ onDismiss }: { onDismiss: () => void }) {
  return (
    <div
      role="status"
      className="flex items-start gap-2 border-b border-border bg-panel-2 px-pad py-1 text-small"
    >
      <div className="min-w-0 flex-1">
        <p>
          The history loads slowly because the repository has no commit-graph file. Writing one speeds up the
          history and the graph; Burl does not write it for you.
        </p>
        <pre className="overflow-x-auto font-mono select-all">
          git commit-graph write --reachable --changed-paths
        </pre>
        <p className="text-muted">
          Or run <code className="font-mono select-all">git maintenance start</code> to keep it up to date.
        </p>
      </div>
      <button
        type="button"
        className="shrink-0 rounded-ui border border-border bg-bg px-2 hover:bg-hover"
        onClick={onDismiss}
      >
        Dismiss
      </button>
    </div>
  );
}
