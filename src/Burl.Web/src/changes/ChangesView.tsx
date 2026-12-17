import { useQueries, useQuery } from '@tanstack/react-query';
import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { Link, useNavigate, useParams, useSearchParams } from 'react-router';
import { queryKeys } from '../api/queryKeys';
import { fetchChangedFiles, fetchStatus, fetchUntracked } from '../api/repositories';
import { usePreferences } from '../app/usePreferences';
import type { Direction } from '../diff/navigation';
import { useDirtyPaths } from '../edit/useEditBuffers';
import { ContextMenu } from '../ui/ContextMenu';
import { ErrorMessage } from '../ui/ErrorMessage';
import { SplitPane } from '../ui/SplitPane';
import { ChangeDiff } from './ChangeDiff';
import { ChangeList, type ChangeListHandle } from './ChangeList';
import { expandUntracked, groupChanges, limitToPaths, revisionGroup, type ChangeItem } from './changeGroups';
import { flatRows, treeRows, visibleItems } from './changeRows';
import { RevisionPicker } from './RevisionPicker';
import { compareFileSearch, isScoped, readScope, type ChangesScope } from './scope';

function emptyText(scope: ChangesScope): string {
  if (scope.rev !== null) {
    return `No differences. The working tree matches ${scope.label ?? scope.rev}.`;
  }
  return scope.paths.length > 0 ? 'No changes in these paths.' : 'No changes. The working tree matches HEAD.';
}

/** Whether a file can be compared with a revision: untracked paths are in no revision. */
function compareAvailability(item: ChangeItem, hasCommits: boolean): { disabled: boolean; title?: string } {
  if (item.type === 'Untracked') {
    return { disabled: true, title: 'Untracked files are not in any revision.' };
  }
  return hasCommits ? { disabled: false } : { disabled: true, title: 'The repository has no commits yet.' };
}

function PaneHeader({
  title,
  detail,
  children,
}: {
  title: string;
  detail?: string | undefined;
  children?: React.ReactNode;
}) {
  return (
    <div className="flex h-pane-head shrink-0 items-center gap-2 border-b border-border bg-panel-2 px-pad text-small">
      <span className="font-semibold">{title}</span>
      {detail !== undefined && <span className="truncate text-muted">{detail}</span>}
      <span className="flex-1" />
      {children}
    </div>
  );
}

/** States what the list is limited to (set by `burl diff`), with a way back to all changes. */
function ScopeBar({ repoId, scope }: { repoId: string; scope: ChangesScope }) {
  const parts = [
    scope.rev === null ? null : `Working tree vs ${scope.label ?? ''} (${scope.rev.slice(0, 7)})`,
    scope.paths.length === 0 ? null : `Limited to ${scope.paths.join(', ')}`,
  ].filter((part) => part !== null);
  return (
    <div
      role="status"
      className="flex shrink-0 items-center gap-2 border-b border-border bg-select px-pad py-0.5 text-small"
    >
      <span className="min-w-0 flex-1 truncate" title={parts.join(' · ')}>
        {parts.join(' · ')}
      </span>
      <Link to={`/repo/${repoId}/changes`} className="shrink-0 text-accent hover:underline">
        Show all changes
      </Link>
    </div>
  );
}

/**
 * Changes view (section 5): grouped change list on the left, the diff of the selection (`?change=`, kept in the
 * URL) on the right. F7 past the last change of a file continues with the next file of the list. The URL can
 * compare the working tree with a revision (`?rev=`), limit the list to paths (`?path=`) and select the first
 * staged change (`?staged=1`), as `burl diff` asks. A file's context menu compares it with a branch or revision.
 */
export function ChangesView() {
  const { repoId = '' } = useParams();
  const [search, setSearch] = useSearchParams();
  const [expanded, setExpanded] = useState<ReadonlySet<string>>(new Set());
  const [collapsed, setCollapsed] = useState<ReadonlySet<string>>(new Set());
  const { preferences, update } = usePreferences();
  const tree = preferences?.changeListLayout === 'Tree';
  const [entry, setEntry] = useState<{ key: string; at: 'first' | 'last' } | null>(null);
  const [menu, setMenu] = useState<{ item: ChangeItem; x: number; y: number } | null>(null);
  const [comparing, setComparing] = useState<ChangeItem | null>(null);
  const list = useRef<ChangeListHandle>(null);
  const dirtyPaths = useDirtyPaths(repoId);
  /** The query string after which the list takes the focus once it is loaded. */
  const focusListAt = useRef<string | null>(null);
  const navigate = useNavigate();
  const closeMenu = useCallback(() => {
    setMenu(null);
    list.current?.focus();
  }, []);
  const scope = useMemo(() => readScope(search), [search]);
  const status = useQuery({ queryKey: queryKeys.status(repoId), queryFn: () => fetchStatus(repoId) });
  const changed = useQuery({
    queryKey: queryKeys.changedFiles(repoId, scope.rev ?? '', 'worktree', scope.paths),
    queryFn: () => fetchChangedFiles(repoId, scope.rev ?? '', 'worktree', scope.paths),
    enabled: scope.rev !== null,
  });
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
    () =>
      scope.rev === null
        ? limitToPaths(expandUntracked(groupChanges(status.data?.entries ?? []), untrackedFiles), scope.paths)
        : revisionGroup(changed.data ?? [], { rev: scope.rev, label: scope.label ?? scope.rev }),
    [scope, status.data, changed.data, untrackedFiles],
  );
  const listQuery = scope.rev === null ? status : changed;

  useEffect(() => {
    if (focusListAt.current === `?${search.toString()}` && !listQuery.isFetching) {
      focusListAt.current = null;
      list.current?.focus();
    }
  });
  const rows = useMemo(
    () => (tree ? treeRows(groups, collapsed) : flatRows(groups)),
    [tree, groups, collapsed],
  );
  const items = useMemo(() => groups.flatMap((group) => group.items), [groups]);
  const shown = useMemo(() => visibleItems(rows), [rows]);
  const selectedKey = search.get('change');
  const selected =
    items.find((item) => item.key === selectedKey) ??
    (selectedKey === null && scope.staged ? (items.find((item) => item.group === 'staged') ?? null) : null);
  const count = groups.reduce(
    (total, group) => total + group.items.filter((item) => item.parent === undefined).length,
    0,
  );
  const hasCommits = status.data?.branch.commit !== null && status.data?.branch.commit !== undefined;

  const select = (item: ChangeItem, at: 'first' | 'last' | null = null) => {
    setEntry(at === null ? null : { key: item.key, at });
    // Synchronous, so a key pressed right after a click moves on from the new selection.
    setSearch(
      (previous) => {
        const next = new URLSearchParams(previous);
        next.set('change', item.key);
        return next;
      },
      { replace: true, flushSync: true },
    );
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

  const toggleTreeDirectory = (key: string) => {
    setCollapsed((current) => {
      const next = new Set(current);
      if (!next.delete(key)) {
        next.add(key);
      }
      return next;
    });
  };

  const navigateFile = (direction: Direction): boolean => {
    const files = shown.filter((item) => !item.isDirectory);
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
          <PaneHeader title="Changes" detail={listQuery.data === undefined ? undefined : String(count)}>
            {preferences !== undefined && (
              <button
                type="button"
                aria-pressed={tree}
                title={tree ? 'Show as a flat list' : 'Group by directory'}
                className={`h-5 rounded-ui border px-1.5 ${tree ? 'border-accent bg-select text-text' : 'border-border text-muted hover:bg-hover'}`}
                onClick={() => {
                  update({ changeListLayout: tree ? 'Flat' : 'Tree' });
                }}
              >
                Tree
              </button>
            )}
          </PaneHeader>
          {isScoped(scope) && <ScopeBar repoId={repoId} scope={scope} />}
          {listQuery.error !== null && (
            <div className="p-pad">
              <ErrorMessage error={listQuery.error} />
            </div>
          )}
          {listQuery.data !== undefined && count === 0 && (
            <p className="p-pad text-muted">{emptyText(scope)}</p>
          )}
          {count > 0 && (
            <ChangeList
              rows={rows}
              selectedKey={selected?.key ?? null}
              expanded={expanded}
              dirtyPaths={dirtyPaths}
              ref={list}
              onToggleDirectory={toggleTreeDirectory}
              onContextMenu={(item, position) => {
                setMenu({ item, ...position });
              }}
              onSelect={(item) => {
                if (item.isDirectory) {
                  toggleDirectory(item);
                }
                select(item);
              }}
            />
          )}
          {menu !== null && (
            <ContextMenu
              x={menu.x}
              y={menu.y}
              label={menu.item.path}
              onClose={closeMenu}
              actions={[
                {
                  label: 'Compare with branch or revision…',
                  ...compareAvailability(menu.item, hasCommits),
                  onSelect: () => {
                    setComparing(menu.item);
                  },
                },
              ]}
            />
          )}
          {comparing !== null && (
            <RevisionPicker
              repoId={repoId}
              path={comparing.path}
              onClose={() => {
                setComparing(null);
                list.current?.focus();
              }}
              onChoose={(revision) => {
                setComparing(null);
                const target = compareFileSearch(revision, comparing.path, comparing.originalPath);
                focusListAt.current = target;
                void navigate(`/repo/${repoId}/changes${target}`);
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
