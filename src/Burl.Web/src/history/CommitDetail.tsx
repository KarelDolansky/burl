import { useQuery } from '@tanstack/react-query';
import { useMemo, useState } from 'react';
import { fetchCommit, type CommitDetail as Detail } from '../api/history';
import { queryKeys } from '../api/queryKeys';
import { usePreferences } from '../app/usePreferences';
import { ChangeList } from '../changes/ChangeList';
import { flatRows, treeRows } from '../changes/changeRows';
import { LayoutToggle } from '../changes/LayoutToggle';
import { ErrorMessage } from '../ui/ErrorMessage';
import { PaneHeader } from '../ui/PaneHeader';
import { commitFiles } from './commitFiles';
import { describeSignature, splitMessage } from './commitText';
import { RefLabelChip } from './RefLabelChip';
import type { RefLabel } from './refLabels';
import { absoluteTime } from './relativeTime';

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
        <span className="font-semibold">{identity.name}</span>{' '}
        <span className="text-muted">&lt;{identity.email}&gt;</span>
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
  const commit = useQuery({
    queryKey: queryKeys.commit(repoId, commitId),
    queryFn: () => fetchCommit(repoId, commitId),
    staleTime: Number.POSITIVE_INFINITY,
  });
  const { preferences } = usePreferences();
  const tree = preferences?.changeListLayout === 'Tree';
  const [collapsed, setCollapsed] = useState<ReadonlySet<string>>(new Set());
  const [pickedFile, setPickedFile] = useState<string | null>(null);
  const selectedFile = openedPath === null ? pickedFile : `commit:${openedPath}`;
  const files = useMemo(
    () => commitFiles(commitId, commit.data?.parents[0] ?? null, commit.data?.files ?? []),
    [commitId, commit.data],
  );
  // The pane header names the files, so the list leaves out its group row.
  const rows = useMemo(
    () =>
      (tree ? treeRows(files.groups, collapsed) : flatRows(files.groups)).filter(
        (row) => row.kind !== 'group',
      ),
    [tree, files, collapsed],
  );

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
        <h2 className="font-semibold break-words">{subject}</h2>
        {labels.length > 0 && (
          <div className="mt-1 flex flex-wrap gap-1">
            {labels.map((label) => (
              <RefLabelChip key={label.key} label={label} />
            ))}
          </div>
        )}
        {body !== '' && <p className="mt-2 font-mono text-small break-words whitespace-pre-wrap">{body}</p>}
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
              <dd className={signature.good ? 'text-lane-2' : 'text-lane-4'}>{signature.text}</dd>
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
        <ChangeList
          label="Files of the commit"
          rows={rows}
          selectedKey={selectedFile}
          counts={files.counts}
          onSelect={(item) => {
            setPickedFile(item.key);
            if (openedPath !== null) {
              onOpenFile(item.path);
            }
          }}
          onOpen={(item) => {
            onOpenFile(item.path);
          }}
          onToggleDirectory={(key) => {
            setCollapsed((current) => {
              const next = new Set(current);
              if (!next.delete(key)) {
                next.add(key);
              }
              return next;
            });
          }}
        />
      )}
    </section>
  );
}
