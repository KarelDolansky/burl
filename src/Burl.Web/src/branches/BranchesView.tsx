import { useQuery } from '@tanstack/react-query';
import { useVirtualizer } from '@tanstack/react-virtual';
import { useMemo, useRef, useState, type KeyboardEvent } from 'react';
import { useNavigate, useParams } from 'react-router';
import { fetchSubmodules, fetchWorktrees, type Submodule, type Worktree } from '../api/branches';
import { fetchRefs, fetchTracking, type GitRef } from '../api/history';
import { queryKeys } from '../api/queryKeys';
import { listRepositories } from '../api/repositories';
import { useOpenRepository } from '../app/useOpenRepository';
import { absoluteTime, relativeTime } from '../history/relativeTime';
import { TrackingBadge } from '../history/TrackingBadge';
import { chordOf } from '../keyboard/chords';
import { useKeymap } from '../keyboard/useCommand';
import { DismissibleError } from '../ui/DismissibleError';
import { ErrorMessage } from '../ui/ErrorMessage';
import { listMoveTarget } from '../ui/listKeys';
import { useCopyText } from '../ui/useCopyText';
import { PaneHeader } from '../ui/PaneHeader';
import { useDebouncedValue } from '../ui/useDebouncedValue';
import { branchRows, copyTextOf, shortBranch, type BranchRow, type BranchSectionId } from './branchRows';

const rowHeight = 22;

const submoduleStates: Record<Submodule['state'], string> = {
  UpToDate: 'Up to date',
  NotInitialized: 'Not initialised',
  CommitChanged: 'Other commit checked out',
  Conflict: 'Conflict',
};

function rowKey(row: BranchRow): string {
  switch (row.kind) {
    case 'section':
      return `section:${row.id}`;
    case 'ref':
      return `ref:${row.ref.fullName}`;
    case 'worktree':
      return `worktree:${row.worktree.path}`;
    case 'submodule':
      return `submodule:${row.submodule.path}`;
  }
}

/** Why a worktree or submodule cannot be opened in a tab; null when it can. */
function cannotOpen(row: BranchRow): string | null {
  if (row.kind === 'worktree') {
    if (row.worktree.isCurrent) {
      return 'This worktree is open in this tab.';
    }
    return row.worktree.isPrunable ? 'Its directory no longer exists.' : null;
  }
  if (row.kind === 'submodule') {
    return row.submodule.state === 'NotInitialized' ? 'The submodule is not initialised.' : null;
  }
  return null;
}

function Flag({ children, title }: { children: React.ReactNode; title?: string | undefined }) {
  return (
    <span
      title={title}
      className="shrink-0 rounded-full border border-border bg-panel-2 px-1 text-[11px] text-muted"
    >
      {children}
    </span>
  );
}

function RefCells({ gitRef, now }: { gitRef: GitRef; now: Date }) {
  const date = new Date(gitRef.tip.committedAt);
  return (
    <>
      {gitRef.upstream !== null && gitRef.upstream !== undefined && (
        <span className="w-40 shrink-0 truncate text-small text-muted" title={`Upstream: ${gitRef.upstream}`}>
          {gitRef.upstream}
        </span>
      )}
      <span className="min-w-0 flex-1 truncate">{gitRef.tip.subject}</span>
      <span className="w-32 shrink-0 truncate text-muted">{gitRef.tip.authorName}</span>
      <span className="w-24 shrink-0 truncate text-right text-muted" title={absoluteTime(date)}>
        {relativeTime(date, now)}
      </span>
    </>
  );
}

function WorktreeCells({ worktree }: { worktree: Worktree }) {
  const checkout =
    worktree.branch !== null
      ? shortBranch(worktree.branch)
      : worktree.head !== null
        ? `detached at ${worktree.head.slice(0, 7)}`
        : null;
  return (
    <>
      {checkout !== null && <span className="w-48 shrink-0 truncate text-muted">{checkout}</span>}
      {worktree.isMain && <Flag>main</Flag>}
      {worktree.isCurrent && <Flag>open here</Flag>}
      {worktree.isBare && <Flag>bare</Flag>}
      {worktree.isLocked && <Flag title={worktree.lockReason ?? undefined}>locked</Flag>}
      {worktree.isPrunable && <Flag title="Its directory no longer exists">missing</Flag>}
    </>
  );
}

function SubmoduleCells({ submodule }: { submodule: Submodule }) {
  return (
    <>
      <span className="w-48 shrink-0 truncate text-muted">{submoduleStates[submodule.state]}</span>
      <span className="w-20 shrink-0 font-mono text-small text-muted" title={submodule.commit}>
        {submodule.commit.slice(0, 7)}
      </span>
      <span className="w-40 shrink-0 truncate text-muted">{submodule.description ?? ''}</span>
    </>
  );
}

/**
 * Branches view (section 5): local branches with upstream, ahead/behind and last commit, remote branches, tags,
 * worktrees and submodules. Choosing a ref shows its history; a worktree or an initialised submodule opens in a new
 * tab.
 */
export function BranchesView() {
  const { repoId = '' } = useParams();
  const navigate = useNavigate();
  const open = useOpenRepository();
  const refs = useQuery({ queryKey: queryKeys.refs(repoId), queryFn: () => fetchRefs(repoId) });
  const worktrees = useQuery({
    queryKey: queryKeys.worktrees(repoId),
    queryFn: () => fetchWorktrees(repoId),
  });
  const submodules = useQuery({
    queryKey: queryKeys.submodules(repoId),
    queryFn: () => fetchSubmodules(repoId),
  });
  const repositories = useQuery({ queryKey: queryKeys.repositories, queryFn: listRepositories });
  const workingTree = repositories.data?.find((repository) => repository.id === repoId)?.workingTree ?? null;
  const [filter, setFilter] = useState('');
  const [collapsed, setCollapsed] = useState<ReadonlySet<BranchSectionId>>(new Set());
  const [active, setActive] = useState<string | null>(null);
  const scroller = useRef<HTMLDivElement>(null);
  const keymap = useKeymap();
  const clipboard = useCopyText();
  const rows = useMemo(
    () => branchRows(refs.data ?? [], worktrees.data ?? [], submodules.data ?? [], filter, collapsed),
    [refs.data, worktrees.data, submodules.data, filter, collapsed],
  );
  const now = useMemo(() => new Date(refs.dataUpdatedAt), [refs.dataUpdatedAt]);
  const virtualizer = useVirtualizer({
    count: rows.length,
    getScrollElement: () => scroller.current,
    estimateSize: () => rowHeight,
    overscan: 10,
  });
  const virtualItems = virtualizer.getVirtualItems();

  const visibleBranches = useMemo(
    () =>
      [
        ...new Set(
          virtualItems.flatMap((item) => {
            const row = rows[item.index];
            return row?.kind === 'ref' &&
              row.ref.kind === 'Branch' &&
              row.ref.upstream !== null &&
              row.ref.upstream !== undefined
              ? [row.ref.fullName]
              : [];
          }),
        ),
      ].sort(),
    [virtualItems, rows],
  );
  const trackedBranches = useDebouncedValue(visibleBranches, 150);
  const tracking = useQuery({
    queryKey: queryKeys.tracking(repoId, trackedBranches),
    queryFn: () => fetchTracking(repoId, trackedBranches),
    enabled: trackedBranches.length > 0,
    placeholderData: (previous) => previous,
  });
  const trackingByBranch = useMemo(
    () => new Map((tracking.data ?? []).map((state) => [state.branch, state])),
    [tracking.data],
  );

  const activate = (row: BranchRow) => {
    switch (row.kind) {
      case 'section':
        setCollapsed((current) => {
          const next = new Set(current);
          if (!next.delete(row.id)) {
            next.add(row.id);
          }
          return next;
        });
        return;
      case 'ref':
        void navigate(`/repo/${repoId}/history?${new URLSearchParams({ ref: row.ref.fullName }).toString()}`);
        return;
      case 'worktree':
        if (cannotOpen(row) === null) {
          open.mutate({ path: row.worktree.path });
        }
        return;
      case 'submodule':
        if (cannotOpen(row) === null && workingTree !== null) {
          open.mutate({ path: `${workingTree}/${row.submodule.path}` });
        }
        return;
    }
  };

  const onKeyDown = (event: KeyboardEvent) => {
    const index = rows.findIndex((row) => rowKey(row) === active);
    const current = rows[index];
    const copyText = current === undefined ? null : copyTextOf(current);
    if (copyText !== null && keymap.isPressed('list.copy', chordOf(event.nativeEvent))) {
      event.preventDefault();
      clipboard.copy(copyText);
      return;
    }
    const target = listMoveTarget(event, index, rows.length);
    if (target !== null) {
      event.preventDefault();
      const row = rows[target];
      if (row !== undefined) {
        setActive(rowKey(row));
        virtualizer.scrollToIndex(target, { align: 'auto' });
      }
      return;
    }
    if (current !== undefined && event.key === 'Enter') {
      event.preventDefault();
      activate(current);
    }
  };

  const error = refs.error ?? worktrees.error ?? submodules.error ?? open.error;
  return (
    <main aria-label="Branches view" className="flex min-w-0 flex-1 flex-col bg-bg">
      <PaneHeader title="Branches" detail={refs.data === undefined ? undefined : String(refs.data.length)}>
        <input
          type="search"
          aria-label="Find a branch, tag, worktree or submodule"
          placeholder="Find"
          className="h-5 w-56 rounded-ui border border-border bg-bg px-1 text-small"
          value={filter}
          onChange={(event) => {
            setFilter(event.target.value);
          }}
        />
      </PaneHeader>
      {error !== null && (
        <div className="p-pad">
          <ErrorMessage error={error} />
        </div>
      )}
      {clipboard.failure !== null && (
        <DismissibleError error={clipboard.failure} onDismiss={clipboard.dismiss} />
      )}
      {refs.data !== undefined && rows.length === 0 && (
        <p className="p-pad text-muted">{filter.trim() === '' ? 'No branches yet.' : 'Nothing matches.'}</p>
      )}
      <div
        ref={scroller}
        role="listbox"
        aria-label="Branches, tags, worktrees and submodules"
        aria-activedescendant={active === null ? undefined : `branches-${active}`}
        tabIndex={0}
        className="min-h-0 flex-1 overflow-y-auto bg-panel outline-none focus-visible:outline-2"
        onKeyDown={onKeyDown}
      >
        <div className="relative w-full" style={{ height: virtualizer.getTotalSize() }}>
          {virtualItems.map((virtual) => {
            const row = rows[virtual.index];
            if (row === undefined) {
              return null;
            }
            const key = rowKey(row);
            const style = { height: rowHeight, transform: `translateY(${String(virtual.start)}px)` };
            if (row.kind === 'section') {
              return (
                <button
                  key={key}
                  id={`branches-${key}`}
                  type="button"
                  tabIndex={-1}
                  aria-expanded={!row.collapsed}
                  style={style}
                  className={`absolute top-0 left-0 flex w-full items-center gap-1 px-pad text-left text-small font-semibold tracking-[0.04em] text-muted uppercase hover:bg-hover ${
                    key === active ? 'outline outline-1 -outline-offset-1 outline-focus' : ''
                  }`}
                  onClick={() => {
                    setActive(key);
                    activate(row);
                  }}
                >
                  <span aria-hidden="true" className="inline-block w-2">
                    {row.collapsed ? '▸' : '▾'}
                  </span>
                  {row.label}
                  <span className="font-mono font-normal">{row.count}</span>
                </button>
              );
            }
            const blocked = cannotOpen(row);
            const name =
              row.kind === 'ref'
                ? row.ref.name
                : row.kind === 'worktree'
                  ? row.worktree.path
                  : row.submodule.path;
            const state = row.kind === 'ref' ? trackingByBranch.get(row.ref.fullName) : undefined;
            return (
              <div
                key={key}
                id={`branches-${key}`}
                role="option"
                aria-label={name}
                aria-selected={key === active}
                title={row.kind === 'ref' ? row.ref.fullName : (blocked ?? undefined)}
                style={style}
                className={`absolute top-0 left-0 flex w-full cursor-default items-center gap-3 px-pad hover:bg-hover ${
                  key === active ? 'bg-select' : ''
                }`}
                onClick={() => {
                  scroller.current?.focus({ preventScroll: true });
                  setActive(key);
                  if (row.kind === 'ref') {
                    activate(row);
                  }
                }}
                onDoubleClick={() => {
                  if (row.kind !== 'ref') {
                    activate(row);
                  }
                }}
              >
                <span
                  className={`w-64 shrink-0 truncate pl-3 ${row.kind === 'ref' && row.ref.isHead ? 'font-semibold' : ''}`}
                >
                  {name}
                </span>
                {state !== undefined && (
                  <TrackingBadge
                    ahead={state.ahead}
                    behind={state.behind}
                    gone={state.gone}
                    upstream={state.upstream}
                  />
                )}
                {row.kind === 'ref' && <RefCells gitRef={row.ref} now={now} />}
                {row.kind === 'worktree' && <WorktreeCells worktree={row.worktree} />}
                {row.kind === 'submodule' && <SubmoduleCells submodule={row.submodule} />}
                {row.kind !== 'ref' && (
                  <>
                    <span className="flex-1" />
                    <button
                      type="button"
                      tabIndex={-1}
                      disabled={blocked !== null || open.isPending}
                      title={blocked ?? 'Open in a new tab'}
                      className="h-5 shrink-0 rounded-ui border border-border bg-bg px-2 text-small hover:bg-hover disabled:opacity-40"
                      onClick={(event) => {
                        event.stopPropagation();
                        activate(row);
                      }}
                    >
                      Open
                    </button>
                  </>
                )}
              </div>
            );
          })}
        </div>
      </div>
    </main>
  );
}
