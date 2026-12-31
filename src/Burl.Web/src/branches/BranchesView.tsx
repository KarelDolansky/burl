import { useVirtualizer } from '@tanstack/react-virtual';
import { useQuery } from '@tanstack/react-query';
import { useCallback, useContext, useMemo, useRef, useState, type KeyboardEvent } from 'react';
import { useNavigate, useParams } from 'react-router';
import { useRemeasure, useRowHeight } from '../ui/rowHeight';
import { fetchSubmodules, fetchWorktrees, type Submodule, type Worktree } from '../api/branches';
import { fetchTracking, type GitRef } from '../api/history';
import { queryKeys } from '../api/queryKeys';
import { listRepositories } from '../api/repositories';
import { useRefs, useUnreadableRefs } from '../app/useRefs';
import { ContextMenu, type MenuAction } from '../ui/ContextMenu';
import { useKeySet } from '../app/useKeySet';
import { useOpenRepository } from '../app/useOpenRepository';
import { useRepositoryAccess } from '../app/repositoryAccess';
import { useRepositoryStatus } from '../app/useRepositoryStatus';
import { absoluteTime, relativeTime } from '../history/relativeTime';
import { TrackingBadge } from '../history/TrackingBadge';
import { chordOf } from '../keyboard/chords';
import { KeyboardContext } from '../keyboard/keyboardContext';
import { useKeymap } from '../keyboard/useCommand';
import { DismissibleError } from '../ui/DismissibleError';
import { ErrorMessage } from '../ui/ErrorMessage';
import { listMoveTarget } from '../ui/listKeys';
import { useCopyText } from '../ui/useCopyText';
import { PaneHeader } from '../ui/PaneHeader';
import { useDebouncedValue } from '../ui/useDebouncedValue';
import { branchRows, copyTextOf, localNameOf, shortBranch, type BranchRow } from './branchRows';
import { useOperationActions } from '../operations/useOperationActions';
import { useNow } from '../ui/useNow';
import { useViewList } from '../workspace/viewFocus';
import { UnreadableRefsNotice } from './UnreadableRefsNotice';
import { useBranchActions } from './useBranchActions';
import { visibleText } from '../ui/visibleText';

const submoduleStates: Record<Submodule['state'], string> = {
  UpToDate: 'Up to date',
  NotInitialized: 'Not initialised',
  CommitChanged: 'Other commit checked out',
  Conflict: 'Conflict',
  Unreadable: 'Cannot be read',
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
      {gitRef.upstream !== null &&
        gitRef.upstream !== undefined &&
        localNameOf(gitRef.upstream) !== gitRef.name && (
          <span
            className="w-[14.5em] shrink-0 truncate text-small text-muted"
            title={`Upstream: ${gitRef.upstream}`}
          >
            {visibleText(gitRef.upstream)}
          </span>
        )}
      <span className="min-w-0 flex-1 truncate text-muted">{gitRef.tip.subject}</span>
      <span className="w-[10.2em] shrink-0 truncate text-muted">{visibleText(gitRef.tip.authorName)}</span>
      <span className="w-[7.7em] shrink-0 truncate text-right text-muted" title={absoluteTime(date)}>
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
      {checkout !== null && <span className="w-[15.4em] shrink-0 truncate text-muted">{checkout}</span>}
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
      <span className="w-[15.4em] shrink-0 truncate text-muted" title={submodule.problem ?? undefined}>
        {submoduleStates[submodule.state]}
      </span>
      <span className="w-[7.3em] shrink-0 font-mono text-small text-muted" title={submodule.commit}>
        {submodule.commit.slice(0, 7)}
      </span>
      <span className="w-[12.8em] shrink-0 truncate text-muted">{submodule.description ?? ''}</span>
    </>
  );
}

/**
 * Branches view (section 5): local branches with upstream, ahead/behind and last commit, remote branches, tags,
 * worktrees and submodules. Choosing a ref shows its history; a worktree or an initialised submodule opens in a new
 * tab. A ref's context menu switches to a branch, checks out a remote branch or a tag, and creates, renames or
 * deletes branches; "New branch…" starts one at HEAD.
 */
export function BranchesView() {
  const { repoId = '' } = useParams();
  const navigate = useNavigate();
  const open = useOpenRepository();
  const access = useRepositoryAccess();
  const refs = useRefs(repoId);
  const unreadable = useUnreadableRefs(repoId).data ?? [];
  const worktrees = useQuery({
    queryKey: queryKeys.worktrees(repoId),
    queryFn: ({ signal }) => fetchWorktrees(repoId, signal),
  });
  const submodules = useQuery({
    queryKey: queryKeys.submodules(repoId),
    queryFn: ({ signal }) => fetchSubmodules(repoId, signal),
  });
  const repositories = useQuery({ queryKey: queryKeys.repositories, queryFn: listRepositories });
  const workingTree = repositories.data?.find((repository) => repository.id === repoId)?.workingTree ?? null;
  const [filter, setFilter] = useState('');
  const [collapsed, toggleSection] = useKeySet(repoId, 'branches.collapsed');
  const [active, setActive] = useState<string | null>(null);
  const [menu, setMenu] = useState<{ gitRef: GitRef; x: number; y: number } | null>(null);
  const focusList = useCallback(() => {
    scroller.current?.focus({ preventScroll: true });
  }, []);
  const actions = useBranchActions(repoId, workingTree !== null, focusList);
  const { writes } = actions;
  const operations = useOperationActions(repoId, workingTree !== null, focusList);
  const status = useRepositoryStatus(repoId);
  const headCommit = status.data?.branch.commit ?? null;
  const scroller = useRef<HTMLDivElement>(null);
  useViewList(scroller);
  const keymap = useKeymap();
  const { run: runCommand } = useContext(KeyboardContext);
  const clipboard = useCopyText();
  const rows = useMemo(
    () => branchRows(refs.data ?? [], worktrees.data ?? [], submodules.data ?? [], filter, collapsed),
    [refs.data, worktrees.data, submodules.data, filter, collapsed],
  );
  const now = useNow();
  const rowHeight = useRowHeight();
  const virtualizer = useVirtualizer({
    count: rows.length,
    getScrollElement: () => scroller.current,
    estimateSize: () => rowHeight,
    overscan: 10,
  });
  useRemeasure(virtualizer, rowHeight);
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
    queryFn: ({ signal }) => fetchTracking(repoId, trackedBranches, signal),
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
        toggleSection(row.id);
        return;
      case 'ref':
        void navigate(`/repo/${repoId}/history?${new URLSearchParams({ ref: row.ref.fullName }).toString()}`);
        return;
      case 'worktree':
        if (cannotOpen(row) === null) {
          open.mutate({ path: access.locate(row.worktree.path) });
        }
        return;
      case 'submodule':
        if (cannotOpen(row) === null && workingTree !== null) {
          open.mutate({ path: access.locate(`${workingTree}/${row.submodule.path}`) });
        }
        return;
    }
  };

  const refActions = (gitRef: GitRef): MenuAction[] =>
    access.writable ? writableRefActions(gitRef) : [historyAction(gitRef)];

  const historyAction = (gitRef: GitRef): MenuAction => ({
    label: 'Show history',
    onSelect: () => {
      void navigate(`/repo/${repoId}/history?${new URLSearchParams({ ref: gitRef.fullName }).toString()}`);
    },
  });

  const writableRefActions = (gitRef: GitRef): MenuAction[] => {
    const newBranch: MenuAction = {
      label: 'New branch from here…',
      onSelect: () => {
        actions.create(gitRef.fullName, gitRef.name);
      },
    };
    const history = historyAction(gitRef);
    switch (gitRef.kind) {
      case 'Branch':
        return [
          {
            label: `Switch to ${gitRef.name}`,
            disabled: gitRef.isHead || workingTree === null,
            ...(gitRef.isHead ? { title: 'This branch is checked out.' } : {}),
            onSelect: () => {
              actions.switchTo(gitRef.name);
            },
          },
          newBranch,
          ...operations.menuActions(gitRef.fullName, gitRef.name, gitRef.isHead),
          {
            label: 'Rename…',
            onSelect: () => {
              actions.rename(gitRef.name);
            },
          },
          {
            label: 'Delete…',
            disabled: gitRef.isHead,
            ...(gitRef.isHead ? { title: 'Switch to another branch first.' } : {}),
            onSelect: () => {
              actions.remove(gitRef.name);
            },
          },
          history,
        ];
      case 'RemoteBranch':
        return [
          {
            label: 'Check out as a local branch…',
            disabled: workingTree === null,
            onSelect: () => {
              actions.create(gitRef.fullName, gitRef.name, localNameOf(gitRef.name));
            },
          },
          ...operations.menuActions(gitRef.fullName, gitRef.name),
          history,
        ];
      case 'Tag':
        return [
          {
            label: 'Check out (no branch)',
            disabled: workingTree === null,
            onSelect: () => {
              actions.detach(gitRef.commit, gitRef.name);
            },
          },
          newBranch,
          ...operations.menuActions(gitRef.fullName, gitRef.name),
          {
            label: 'Delete…',
            onSelect: () => {
              actions.deleteTag(gitRef.name, gitRef.commit);
            },
          },
          history,
        ];
    }
  };

  const onKeyDown = (event: KeyboardEvent) => {
    const index = rows.findIndex((row) => rowKey(row) === active);
    const current = rows[index];
    if (current?.kind === 'ref' && (event.key === 'ContextMenu' || (event.key === 'F10' && event.shiftKey))) {
      const element = document.getElementById(`branches-${rowKey(current)}`);
      if (element !== null) {
        event.preventDefault();
        const bounds = element.getBoundingClientRect();
        setMenu({ gitRef: current.ref, x: bounds.left + 24, y: bounds.bottom });
      }
      return;
    }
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
    <section aria-label="Branches view" className="flex min-w-0 flex-1 flex-col bg-bg">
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
        <button
          type="button"
          title={keymap.describe('Commits that no branch, tag or stash reaches any more', 'branch.recover')}
          className="h-5 rounded-ui border border-border px-2 text-small hover:bg-hover"
          onClick={() => {
            runCommand('branch.recover');
          }}
        >
          Lost commits…
        </button>
        {access.writable && (
          <button
            type="button"
            disabled={headCommit === null || writes.pending}
            title={headCommit === null ? 'There is no commit yet.' : 'Create a branch at the current commit'}
            className="h-5 rounded-ui border border-border px-2 text-small hover:bg-hover disabled:opacity-60"
            onClick={() => {
              if (headCommit !== null) {
                actions.create(headCommit, 'the current commit');
              }
            }}
          >
            New branch…
          </button>
        )}
      </PaneHeader>
      {writes.failure !== null && (
        <DismissibleError error={writes.failure} onDismiss={writes.dismissFailure} />
      )}
      {operations.failure !== null && (
        <DismissibleError error={operations.failure} onDismiss={operations.dismissFailure} />
      )}
      {error !== null && (
        <div className="p-pad">
          <ErrorMessage error={error} />
        </div>
      )}
      {clipboard.failure !== null && (
        <DismissibleError error={clipboard.failure} onDismiss={clipboard.dismiss} />
      )}
      {unreadable.length > 0 && <UnreadableRefsNotice refs={unreadable} />}
      {refs.data !== undefined && rows.length === 0 && (
        <p className="p-pad text-muted">{filter.trim() === '' ? 'No branches yet.' : 'Nothing matches.'}</p>
      )}
      <div
        ref={scroller}
        role="listbox"
        aria-label="Branches, tags, worktrees and submodules"
        data-view-list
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
                  className={`absolute top-0 left-0 flex w-full items-center gap-1 border-y border-border bg-panel-2 px-pad text-left font-semibold text-text hover:bg-hover ${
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
                  {visibleText(row.label)}
                  <span className="ml-1 rounded-full bg-select px-1.5 text-small leading-4 font-semibold">
                    {row.count}
                  </span>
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
                onContextMenu={
                  row.kind === 'ref'
                    ? (event) => {
                        event.preventDefault();
                        focusList();
                        setActive(key);
                        setMenu({ gitRef: row.ref, x: event.clientX, y: event.clientY });
                      }
                    : undefined
                }
              >
                <span
                  className={`w-[20.5em] shrink-0 truncate pl-3 font-medium ${row.kind === 'ref' && row.ref.isHead ? 'font-semibold text-accent' : ''}`}
                >
                  {name}
                </span>
                {row.kind === 'ref' && row.ref.kind === 'Branch' && (
                  <span className="flex w-[5.5em] shrink-0">
                    {state !== undefined && (
                      <TrackingBadge
                        ahead={state.ahead}
                        behind={state.behind}
                        gone={state.gone}
                        upstream={state.upstream}
                      />
                    )}
                  </span>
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
      {menu !== null && (
        <ContextMenu
          x={menu.x}
          y={menu.y}
          label={menu.gitRef.name}
          actions={refActions(menu.gitRef)}
          onClose={() => {
            setMenu(null);
            focusList();
          }}
        />
      )}
      {actions.dialogs}
      {operations.dialogs}
    </section>
  );
}
