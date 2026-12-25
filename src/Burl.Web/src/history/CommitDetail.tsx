import { useQuery } from '@tanstack/react-query';
import { DismissibleError } from '../ui/DismissibleError';
import { CommitMessageText } from '../github/CommitMessageText';
import { useGitHub } from '../github/useGitHub';
import { fetchCommit, type CommitDetail as Detail } from '../api/history';
import { queryKeys } from '../api/queryKeys';
import { LayoutToggle } from '../changes/LayoutToggle';
import { ErrorMessage } from '../ui/ErrorMessage';
import { PaneHeader } from '../ui/PaneHeader';
import { AuthorBadge } from './AuthorBadge';
import { CommitFileList } from './CommitFileList';
import { describeSignature, splitMessage } from './commitText';
import { RefLabelChip } from './RefLabelChip';
import type { RefLabel } from './refLabels';
import { absoluteTime } from './relativeTime';
import { visibleText } from '../ui/visibleText';

function CommitLinks({
  label,
  ids,
  onSelect,
}: {
  label: string;
  ids: readonly string[];
  onSelect: (id: string) => void;
}) {
  if (ids.length === 0) {
    return null;
  }
  return (
    <>
      <dt className="text-muted">{label}</dt>
      <dd className="flex flex-wrap gap-x-2">
        {ids.map((id) => (
          <button
            key={id}
            type="button"
            title={id}
            className="font-mono text-small text-accent hover:underline"
            onClick={() => {
              onSelect(id);
            }}
          >
            {id.slice(0, 7)}
          </button>
        ))}
      </dd>
    </>
  );
}

function Person({ label, identity }: { label: string; identity: Detail['author'] }) {
  return (
    <>
      <dt className="text-muted">{label}</dt>
      <dd className="min-w-0">
        <span className="-mt-0.5 mr-[0.4em] inline-block align-middle">
          <AuthorBadge name={identity.name} email={identity.email} />
        </span>
        <span className="font-semibold">{visibleText(identity.name)}</span>{' '}
        <span className="text-muted">&lt;{visibleText(identity.email)}&gt;</span>
        <br />
        <span className="text-muted">{absoluteTime(new Date(identity.date))}</span>
      </dd>
    </>
  );
}

function sameIdentity(a: Detail['author'], b: Detail['author']): boolean {
  return a.name === b.name && a.email === b.email && a.date === b.date;
}

/**
 * Commit detail (section 5): message, author and committer, parents and children as links, ref labels, signature
 * status, then the changed files as a flat list or tree with their line counts.
 */
export function CommitDetail({
  repoId,
  commitId,
  labels,
  childIds,
  onSelectCommit,
  openedPath,
  onOpenFile,
}: {
  repoId: string;
  commitId: string;
  labels: readonly RefLabel[];
  /** Children among the commits loaded in the list. */
  childIds: readonly string[];
  onSelectCommit: (id: string) => void;
  /** The file whose diff is shown, if any; selecting another file then shows its diff. */
  openedPath: string | null;
  /** Shows the diff of a file (Enter, the "show diff" shortcut or a double click). */
  onOpenFile: (path: string) => void;
}) {
  const gitHub = useGitHub(repoId);
  const commit = useQuery({
    queryKey: queryKeys.commit(repoId, commitId),
    queryFn: ({ signal }) => fetchCommit(repoId, commitId, signal),
    staleTime: Number.POSITIVE_INFINITY,
  });
  if (commit.error !== null) {
    return (
      <div className="p-pad">
        <ErrorMessage error={commit.error} />
      </div>
    );
  }
  if (commit.data === undefined) {
    return <p className="p-pad text-muted">Loading commit…</p>;
  }
  const detail = commit.data;
  const { subject, body } = splitMessage(detail.message);
  const signature = describeSignature(detail.signature);
  return (
    <section aria-label="Commit detail" className="flex min-h-0 flex-1 flex-col">
      <div className="max-h-[55%] shrink-0 overflow-y-auto border-b border-border bg-panel p-pad">
        <div className="flex items-start gap-2">
          <h2 className="flex-1 font-semibold break-words">
            <CommitMessageText repoId={repoId} text={subject} onOpenIssue={gitHub.openIssue} />
          </h2>
          {gitHub.openCommit !== null && (
            <button
              type="button"
              className="shrink-0 rounded-ui border border-border px-2 text-small hover:bg-hover"
              onClick={() => {
                gitHub.openCommit?.(detail.id);
              }}
            >
              Open on GitHub
            </button>
          )}
        </div>
        {gitHub.failure !== null && <DismissibleError error={gitHub.failure} onDismiss={gitHub.dismiss} />}
        {labels.length > 0 && (
          <div className="mt-1 flex flex-wrap gap-1">
            {labels.map((label) => (
              <RefLabelChip key={label.key} label={label} />
            ))}
          </div>
        )}
        {body !== '' && (
          <p className="mt-2 font-mono text-small break-words whitespace-pre-wrap">
            <CommitMessageText repoId={repoId} text={body} onOpenIssue={gitHub.openIssue} />
          </p>
        )}
        <dl className="mt-3 grid grid-cols-[auto_1fr] gap-x-3 gap-y-1 text-small">
          <Person label="Author" identity={detail.author} />
          {!sameIdentity(detail.author, detail.committer) && (
            <Person label="Committer" identity={detail.committer} />
          )}
          <dt className="text-muted">Commit</dt>
          <dd className="font-mono break-all select-text">{detail.id}</dd>
          <CommitLinks
            label={detail.parents.length > 1 ? 'Parents' : 'Parent'}
            ids={detail.parents}
            onSelect={onSelectCommit}
          />
          <CommitLinks
            label={childIds.length > 1 ? 'Children' : 'Child'}
            ids={childIds}
            onSelect={onSelectCommit}
          />
          {signature !== null && (
            <>
              <dt className="text-muted">Signature</dt>
              <dd className={signature.good ? 'text-status-ok' : 'text-status-fail'}>{signature.text}</dd>
            </>
          )}
        </dl>
      </div>
      <PaneHeader title="Files" detail={String(detail.files.length)}>
        <LayoutToggle />
      </PaneHeader>
      {detail.files.length === 0 ? (
        <p className="p-pad text-muted">No files changed.</p>
      ) : (
        <CommitFileList
          repoId={repoId}
          label="Files of the commit"
          id={commitId}
          parent={detail.parents[0] ?? null}
          files={detail.files}
          webCommit={detail.id}
          openedPath={openedPath}
          onOpenFile={onOpenFile}
        />
      )}
    </section>
  );
}
