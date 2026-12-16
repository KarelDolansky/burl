import { useQueries, useQuery } from '@tanstack/react-query';
import { useMemo, useState } from 'react';
import { useParams, useSearchParams } from 'react-router';
import { queryKeys } from '../api/queryKeys';
import { fetchStatus, fetchUntracked } from '../api/repositories';
import type { Direction } from '../diff/navigation';
import { ErrorMessage } from '../ui/ErrorMessage';
import { SplitPane } from '../ui/SplitPane';
import { ChangeDiff } from './ChangeDiff';
import { ChangeList } from './ChangeList';
import { expandUntracked, groupChanges, type ChangeItem } from './changeGroups';

function PaneHeader({ title, detail }: { title: string; detail?: string | undefined }) {
  return (
    <div className="flex h-pane-head shrink-0 items-center gap-2 border-b border-border bg-panel-2 px-pad text-small">
      <span className="font-semibold">{title}</span>
      {detail !== undefined && <span className="truncate text-muted">{detail}</span>}
    </div>
  );
}

/**
 * Changes view (section 5): grouped change list on the left, the diff of the selection (`?change=`, kept in the
 * URL) on the right. F7 past the last change of a file continues with the next file of the list.
 */
export function ChangesView() {
  const { repoId = '' } = useParams();
  const [search, setSearch] = useSearchParams();
  const [expanded, setExpanded] = useState<ReadonlySet<string>>(new Set());
  const [entry, setEntry] = useState<{ key: string; at: 'first' | 'last' } | null>(null);
  const status = useQuery({ queryKey: queryKeys.status(repoId), queryFn: () => fetchStatus(repoId) });
  const untracked = useQueries({
    queries: [...expanded].map((dir) => ({
      queryKey: queryKeys.untracked(repoId, dir),
      queryFn: () => fetchUntracked(repoId, dir),
    })),
  });
  const untrackedFiles = useMemo(
    () => new Map([...expanded].map((dir, index) => [dir, untracked[index]?.data ?? []])),
    [expanded, untracked],
  );
  const groups = useMemo(
    () => expandUntracked(groupChanges(status.data?.entries ?? []), untrackedFiles),
    [status.data, untrackedFiles],
  );
  const items = useMemo(() => groups.flatMap((group) => group.items), [groups]);
  const selectedKey = search.get('change');
  const selected = items.find((item) => item.key === selectedKey) ?? null;
  const count = groups.reduce(
    (total, group) => total + group.items.filter((item) => item.parent === undefined).length,
    0,
  );
  const hasCommits = status.data?.branch.commit !== null && status.data?.branch.commit !== undefined;

  const select = (item: ChangeItem, at: 'first' | 'last' | null = null) => {
    setEntry(at === null ? null : { key: item.key, at });
    // Synchronous, so a key pressed right after a click moves on from the new selection.
    setSearch({ change: item.key }, { replace: true, flushSync: true });
  };

  const toggleDirectory = (item: ChangeItem) => {
    setExpanded((current) => {
      const next = new Set(current);
      if (!next.delete(item.path)) {
        next.add(item.path);
      }
      return next;
    });
  };

  const navigateFile = (direction: Direction): boolean => {
    const files = items.filter((item) => !item.isDirectory);
    const index = files.findIndex((item) => item.key === selected?.key);
    const next = files[index + direction];
    if (next === undefined) {
      return false;
    }
    select(next, direction === 1 ? 'first' : 'last');
    return true;
  };

  return (
    <SplitPane
      storageKey="burl.changes.listWidth"
      defaultWidth={300}
      left={
        <>
          <PaneHeader title="Changes" detail={status.data === undefined ? undefined : String(count)} />
          {status.error !== null && (
            <div className="p-pad">
              <ErrorMessage error={status.error} />
            </div>
          )}
          {status.data !== undefined && count === 0 && (
            <p className="p-pad text-muted">No changes. The working tree matches HEAD.</p>
          )}
          {count > 0 && (
            <ChangeList
              groups={groups}
              selectedKey={selected?.key ?? null}
              expanded={expanded}
              onSelect={(item) => {
                if (item.isDirectory) {
                  toggleDirectory(item);
                }
                select(item);
              }}
            />
          )}
        </>
      }
      right={
        selected === null ? (
          <div className="flex flex-1 items-center justify-center bg-bg text-muted">
            Select a file to see its changes.
          </div>
        ) : selected.isDirectory ? (
          <div className="flex flex-1 items-center justify-center bg-bg text-muted">
            Untracked directory {selected.path}. Its files are listed under it.
          </div>
        ) : (
          <ChangeDiff
            key={selected.key}
            repoId={repoId}
            item={selected}
            hasCommits={hasCommits}
            entry={entry?.key === selected.key ? entry.at : null}
            onNavigateFile={navigateFile}
          />
        )
      }
    />
  );
}
