import { useQuery } from '@tanstack/react-query';
import { useMemo } from 'react';
import { useParams, useSearchParams } from 'react-router';
import { queryKeys } from '../api/queryKeys';
import { fetchStatus } from '../api/repositories';
import { ErrorMessage } from '../ui/ErrorMessage';
import { SplitPane } from '../ui/SplitPane';
import { ChangeList } from './ChangeList';
import { groupChanges, type ChangeItem } from './changeGroups';

function PaneHeader({ title, detail }: { title: string; detail?: string | undefined }) {
  return (
    <div className="flex h-pane-head shrink-0 items-center gap-2 border-b border-border bg-panel-2 px-pad text-small">
      <span className="font-semibold">{title}</span>
      {detail !== undefined && <span className="truncate text-muted">{detail}</span>}
    </div>
  );
}

/** Changes view: grouped change list on the left; the selection (`?change=`) is kept in the URL. */
export function ChangesView() {
  const { repoId = '' } = useParams();
  const [search, setSearch] = useSearchParams();
  const status = useQuery({ queryKey: queryKeys.status(repoId), queryFn: () => fetchStatus(repoId) });
  const groups = useMemo(() => groupChanges(status.data?.entries ?? []), [status.data]);
  const selectedKey = search.get('change');
  const selected = useMemo(
    () => groups.flatMap((group) => group.items).find((item) => item.key === selectedKey) ?? null,
    [groups, selectedKey],
  );
  const count = groups.reduce((total, group) => total + group.items.length, 0);

  const select = (item: ChangeItem) => {
    // Synchronous, so a key pressed right after a click moves on from the new selection.
    setSearch({ change: item.key }, { replace: true, flushSync: true });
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
          {count > 0 && <ChangeList groups={groups} selectedKey={selected?.key ?? null} onSelect={select} />}
        </>
      }
      right={
        <>
          <PaneHeader title={selected?.path ?? 'Diff'} />
          <div className="flex flex-1 items-center justify-center bg-bg text-muted">
            {selected === null ? 'Select a file to see its changes.' : null}
          </div>
        </>
      }
    />
  );
}
