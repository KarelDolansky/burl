import { useQuery } from '@tanstack/react-query';
import type { StashEntry } from '../api/branches';
import { fetchCommit } from '../api/history';
import { queryKeys } from '../api/queryKeys';
import { LayoutToggle } from '../changes/LayoutToggle';
import { CommitFileList } from '../history/CommitFileList';
import { absoluteTime } from '../history/relativeTime';
import type { MenuAction } from '../ui/ContextMenu';
import { ErrorMessage } from '../ui/ErrorMessage';
import { PaneHeader } from '../ui/PaneHeader';

/** Which commit of a stash a file belongs to: the stashed changes or the stashed untracked files. */
export type StashPart = 'changes' | 'untracked';

function useCommitDetail(repoId: string, id: string | null) {
  return useQuery({
    queryKey: queryKeys.commit(repoId, id ?? ''),
    queryFn: ({ signal }) => fetchCommit(repoId, id ?? '', signal),
    enabled: id !== null,
    staleTime: Number.POSITIVE_INFINITY,
  });
}

/**
 * Detail of a stash (section 5): its message, the commit it was made on, then the stashed changes against that
 * commit and the stashed untracked files.
 */
export function StashDetail({
  repoId,
  stash,
  opened,
  onOpenFile,
  onSelectCommit,
  actions = [],
}: {
  repoId: string;
  stash: StashEntry;
  /** The file whose diff is shown, if any. */
  opened: { part: StashPart; path: string } | null;
  onOpenFile: (part: StashPart, path: string) => void;
  onSelectCommit: (id: string) => void;
  /** Buttons under the stash's details (apply, pop, drop). */
  actions?: readonly MenuAction[];
}) {
  const changes = useCommitDetail(repoId, stash.commit.id);
  const untracked = useCommitDetail(repoId, stash.untrackedCommit);
  const base = stash.commit.parents[0];
  const error = changes.error ?? untracked.error;

  return (
    <section aria-label="Stash detail" className="flex min-h-0 flex-1 flex-col">
      <div className="shrink-0 border-b border-border bg-panel p-pad">
        <h2 className="font-semibold break-words">{stash.message}</h2>
        <dl className="mt-3 grid grid-cols-[auto_1fr] gap-x-3 gap-y-1 text-small">
          <dt className="text-muted">Stash</dt>
          <dd className="font-mono">{stash.name}</dd>
          <dt className="text-muted">Created</dt>
          <dd>{absoluteTime(new Date(stash.commit.authorDate))}</dd>
          {base !== undefined && (
            <>
              <dt className="text-muted">Made on</dt>
              <dd>
                <button
                  type="button"
                  title={base}
                  className="font-mono text-small text-accent hover:underline"
                  onClick={() => {
                    onSelectCommit(base);
                  }}
                >
                  {base.slice(0, 7)}
                </button>
              </dd>
            </>
          )}
        </dl>
        {actions.length > 0 && (
          <div className="mt-3 flex gap-2">
            {actions.map((action) => (
              <button
                key={action.label}
                type="button"
                disabled={action.disabled}
                title={action.title}
                className="rounded-ui border border-border px-2 text-small hover:bg-hover disabled:text-muted"
                onClick={action.onSelect}
              >
                {action.label}
              </button>
            ))}
          </div>
        )}
      </div>
      {error !== null && (
        <div className="p-pad">
          <ErrorMessage error={error} />
        </div>
      )}
      <PaneHeader
        title="Changes"
        detail={changes.data === undefined ? undefined : String(changes.data.files.length)}
      >
        <LayoutToggle />
      </PaneHeader>
      {changes.data === undefined ? (
        <p className="p-pad text-muted">Loading the stash…</p>
      ) : changes.data.files.length === 0 ? (
        <p className="p-pad text-muted">No tracked files changed.</p>
      ) : (
        <CommitFileList
          repoId={repoId}
          label="Stashed changes"
          id={changes.data.id}
          parent={base ?? null}
          files={changes.data.files}
          openedPath={opened?.part === 'changes' ? opened.path : null}
          onOpenFile={(path) => {
            onOpenFile('changes', path);
          }}
        />
      )}
      {stash.untrackedCommit !== null && (
        <>
          <PaneHeader
            title="Untracked files"
            detail={untracked.data === undefined ? undefined : String(untracked.data.files.length)}
          />
          {untracked.data === undefined ? (
            <p className="p-pad text-muted">Loading the untracked files…</p>
          ) : (
            <CommitFileList
              repoId={repoId}
              label="Stashed untracked files"
              id={untracked.data.id}
              parent={null}
              files={untracked.data.files}
              openedPath={opened?.part === 'untracked' ? opened.path : null}
              onOpenFile={(path) => {
                onOpenFile('untracked', path);
              }}
            />
          )}
        </>
      )}
    </section>
  );
}
