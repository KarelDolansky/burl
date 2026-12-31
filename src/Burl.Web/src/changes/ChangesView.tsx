import { useQueries, useQuery } from '@tanstack/react-query';
import { useCallback, useContext, useEffect, useMemo, useRef, useState } from 'react';
import { Link, useNavigate, useParams, useSearchParams } from 'react-router';
import { queryKeys } from '../api/queryKeys';
import { fetchChangedFiles, fetchUntracked, listRepositories } from '../api/repositories';
import { useItemActions } from '../app/useItemActions';
import { useKeySet } from '../app/useKeySet';
import { useRepositoryAccess } from '../app/repositoryAccess';
import { usePreferences } from '../app/usePreferences';
import type { Direction } from '../diff/navigation';
import { fetchCommitMessageHelp } from '../api/changes';
import type { ConflictSide } from '../api/operations';
import { UnreadableRemoteBranch } from '../app/UnreadableRemoteBranch';
import { StatusError } from '../app/StatusError';
import { useRepositoryStatus } from '../app/useRepositoryStatus';
import { useDirtyPaths } from '../edit/useEditBuffers';
import { KeyboardContext } from '../keyboard/keyboardContext';
import { useKeymap } from '../keyboard/useCommand';
import { stoppedAt, useOperation, waitsToContinue } from '../operations/useOperation';
import { ConfirmDialog } from '../ui/ConfirmDialog';
import { ContextMenu } from '../ui/ContextMenu';
import { DismissibleError } from '../ui/DismissibleError';
import { PaneHeader } from '../ui/PaneHeader';
import { SplitPane } from '../ui/SplitPane';
import { useSelectionAhead } from '../ui/useSelectionAhead';
import { RepositoryOverview } from '../overview/RepositoryOverview';
import { StashNotices } from '../stashes/StashNotices';
import { useStashActions } from '../stashes/useStashActions';
import { ChangeDiff } from './ChangeDiff';
import { ChangeList, type ChangeListHandle, type ListAction } from './ChangeList';
import { CommitBox } from './CommitBox';
import { CommitDraftNotice } from './CommitDraftNotice';
import { sideAction } from './conflictActions';
import { DiscardDialog } from './DiscardDialog';
import { LayoutToggle } from './LayoutToggle';
import { TooLargeToCopy } from './TooLargeToCopy';
import { UndoDiscardBar } from './UndoDiscardBar';
import { useSavedCommitDraft } from './useCommitDraft';
import { useLeaving } from './useLeaving';
import { useWorkingTreeWrites } from './useWorkingTreeWrites';
import { WriteTrustDialog } from './WriteTrustDialog';
import {
  expandUntracked,
  groupChanges,
  limitToPaths,
  revisionGroup,
  type ChangeGroup,
  type ChangeItem,
} from './changeGroups';
import { flatRows, treeRows, visibleItems } from './changeRows';
import {
  extendTo,
  neighbourOf,
  pathsOfAll,
  selectedItems,
  stashBlocker,
  toggleItem,
  type MultiSelection,
} from './changeSelection';
import { RevisionPicker } from './RevisionPicker';
import { compareFileSearch, isScoped, readScope, type ChangesScope } from './scope';

function emptyText(scope: ChangesScope, isBare: boolean): string {
  if (isBare) {
    return 'A bare repository has no working tree.';
  }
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

/** Whether a change can be staged (`stage`), unstaged (`unstage`) or neither (a conflict or a revision). */
function stageDirection(item: ChangeItem): 'stage' | 'unstage' | null {
  switch (item.group) {
    case 'unstaged':
    case 'untracked':
      return 'stage';
    case 'staged':
      return 'unstage';
    default:
      return null;
  }
}

/** Unstaged and untracked changes can be discarded. */
function canDiscard(item: ChangeItem): boolean {
  return item.group === 'unstaged' || item.group === 'untracked';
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
 * staged change (`?staged=1`), as `burl diff` asks. A file's context menu compares it with a branch or revision,
 * copies its path, opens it in the external editor or opens its folder. Without a revision, Space stages or
 * unstages the selected file, Delete asks to discard its changes (with undo), and group labels stage or unstage all.
 * With several files selected (Shift or Ctrl with a click, Shift with the arrows) these and the menu act on all of them;
 * the diff shows the active one.
 * A conflicted file is resolved in its editor; Space marks it as resolved (asking when conflict markers are left), and
 * its menu can replace it with HEAD's or the incoming version.
 */
export function ChangesView() {
  const { repoId = '' } = useParams();
  const [search, setSearch] = useSearchParams();
  const [expanded, toggleUntracked] = useKeySet(repoId, 'changes.expanded');
  const [collapsed, toggleDirectory] = useKeySet(repoId, 'changes.collapsed');
  const { preferences } = usePreferences();
  const tree = preferences?.changeListLayout === 'Tree';
  const [entry, setEntry] = useState<{ key: string; at: 'first' | 'last' } | null>(null);
  const [menu, setMenu] = useState<{ item: ChangeItem; x: number; y: number } | null>(null);
  const itemActions = useItemActions(repoId);
  const access = useRepositoryAccess();
  const keymap = useKeymap();
  const { run: runCommand } = useContext(KeyboardContext);
  const [comparing, setComparing] = useState<ChangeItem | null>(null);
  const [discarding, setDiscarding] = useState<ChangeItem[] | null>(null);
  const [multi, setMulti] = useState<MultiSelection | null>(null);
  const [taking, setTaking] = useState<{ item: ChangeItem; side: ConflictSide } | null>(null);
  const takingDeletes = taking !== null && sideAction(taking.item, taking.side).deletes;
  const { operation } = useOperation(repoId);
  const writes = useWorkingTreeWrites(repoId);
  const stash = useStashActions(repoId, 'changes-stash', () => list.current?.focus());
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
  const status = useRepositoryStatus(repoId);
  const repositories = useQuery({ queryKey: queryKeys.repositories, queryFn: listRepositories });
  const isBare = repositories.data?.find((repository) => repository.id === repoId)?.isBare === true;
  const changed = useQuery({
    queryKey: queryKeys.changedFiles(repoId, scope.rev ?? '', 'worktree', scope.paths),
    queryFn: ({ signal }) => fetchChangedFiles(repoId, scope.rev ?? '', 'worktree', scope.paths, signal),
    enabled: scope.rev !== null,
  });
  const openDirectories = useMemo(
    () =>
      (status.data?.entries ?? [])
        .filter((entry) => entry.isDirectory === true && expanded.has(entry.path))
        .map((entry) => entry.path),
    [status.data, expanded],
  );
  const untracked = useQueries({
    queries: openDirectories.map((dir) => ({
      queryKey: queryKeys.untracked(repoId, dir),
      queryFn: ({ signal }) => fetchUntracked(repoId, dir, signal),
    })),
  });
  const untrackedFiles = useMemo(
    () => new Map(openDirectories.map((dir, index) => [dir, untracked[index]?.data ?? []])),
    [openDirectories, untracked],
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
  const { leaving, add: addLeaving } = useLeaving(items, writes.pending || status.isFetching);
  const shown = useMemo(() => visibleItems(rows), [rows]);
  const shownKey = search.get('change');
  const { ahead, move } = useSelectionAhead<string>(shownKey, (key) => {
    // Synchronous, so a key pressed right after a click moves on from the new selection.
    setSearch(
      (previous) => {
        const next = new URLSearchParams(previous);
        next.set('change', key);
        return next;
      },
      { replace: true, flushSync: true },
    );
  });
  const selectedKey = ahead ?? shownKey;
  const selected =
    items.find((item) => item.key === selectedKey) ??
    (selectedKey === null && scope.staged ? (items.find((item) => item.group === 'staged') ?? null) : null);
  /** The change whose diff is open: the selected one, except while a held key moves the selection on. */
  const opened = ahead === null ? selected : (items.find((item) => item.key === shownKey) ?? selected);
  const count = groups.reduce(
    (total, group) => total + group.items.filter((item) => item.parent === undefined).length,
    0,
  );
  const hasCommits = status.data?.branch.commit !== null && status.data?.branch.commit !== undefined;

  const selection = selectedItems(shown, selected?.key ?? null, multi);

  const select = (
    item: Pick<ChangeItem, 'key'>,
    at: 'first' | 'last' | null = null,
    several: MultiSelection | null = null,
  ) => {
    setEntry(at === null ? null : { key: item.key, at });
    setMulti(several);
    move(item.key);
  };

  const writable = access.writable && scope.rev === null;
  const messageHelp = useQuery({
    queryKey: queryKeys.commitMessage(repoId),
    queryFn: ({ signal }) => fetchCommitMessageHelp(repoId, signal),
    enabled: writable,
  });
  const savedDraft = useSavedCommitDraft(repoId, writable && !isBare);

  /** What an action on `item` changes: the whole selection when the item is part of it, else the item. */
  const targetsOf = (item: ChangeItem) =>
    selection.some((candidate) => candidate.key === item.key) ? selection : [item];

  /** Moves the selection off items that are about to leave the list. */
  const leave = (items: readonly ChangeItem[]) => {
    const active = items.find((item) => item.key === selected?.key);
    const next = active === undefined ? undefined : neighbourOf(shown, active, [...items, ...leaving]);
    if (next !== undefined) {
      select(next);
    }
    addLeaving(items);
  };

  /** Does to all `targets` that allow it what Space does to `item`: stage, unstage or mark as resolved. */
  const toggleStage = (item: ChangeItem, targets: readonly ChangeItem[]) => {
    if (item.group === 'conflicts') {
      writes.resolve(pathsOfAll(targets.filter((target) => target.group === 'conflicts')));
      return;
    }
    const direction = stageDirection(item);
    if (direction === null) {
      return;
    }
    const changed = targets.filter(
      (target) => stageDirection(target) === direction && !leaving.some(({ key }) => key === target.key),
    );
    if (changed.length === 0) {
      return;
    }
    leave(changed);
    if (direction === 'stage') {
      writes.stage(pathsOfAll(changed));
    } else {
      writes.unstage(pathsOfAll(changed));
    }
  };

  const requestDiscard = (targets: readonly ChangeItem[]) => {
    const discarded = targets.filter(canDiscard);
    if (discarded.length > 0) {
      setDiscarding(discarded);
    }
  };

  const requestStash = (targets: readonly ChangeItem[]) => {
    const chosen = new Set(targets.map((target) => target.path));
    stash.stashPaths(
      pathsOfAll(targets),
      items.some((item) => item.group === 'staged' && !chosen.has(item.path)),
    );
  };

  const rowAction = (item: ChangeItem): ListAction | null => {
    if (item.group === 'conflicts') {
      return {
        label: `Mark ${item.path} as resolved`,
        text: '✓',
        onSelect: () => {
          toggleStage(item, [item]);
        },
      };
    }
    const direction = stageDirection(item);
    if (direction === null) {
      return null;
    }
    const onSelect = () => {
      toggleStage(item, [item]);
    };
    return direction === 'stage'
      ? { label: `Stage ${item.path}`, text: '+', onSelect }
      : { label: `Unstage ${item.path}`, text: '−', onSelect };
  };

  const groupAction = (group: ChangeGroup): ListAction | null => {
    switch (group.id) {
      case 'unstaged':
      case 'untracked':
        return {
          label: `Stage all ${group.label.toLowerCase()}`,
          text: 'Stage all',
          onSelect: () => {
            writes.stage(pathsOfAll(group.items));
          },
        };
      case 'conflicts':
        return {
          label: 'Mark all conflicts as resolved',
          text: 'Mark all resolved',
          onSelect: () => {
            writes.resolve(pathsOfAll(group.items));
          },
        };
      case 'staged':
        return {
          label: 'Unstage all',
          text: 'Unstage all',
          onSelect: () => {
            writes.unstage(pathsOfAll(group.items));
          },
        };
      default:
        return null;
    }
  };

  const copyPaths = (targets: readonly ChangeItem[]) => {
    itemActions.copy(targets.map((target) => target.path).join('\n'));
  };

  const writeActions = (item: ChangeItem) => {
    const targets = targetsOf(item);
    /** "Stage", or "Stage (3 selected)" when the action changes that many. */
    const labelOf = (action: string, applies: (target: ChangeItem) => boolean) =>
      targets.length === 1 ? action : `${action} (${String(targets.filter(applies).length)} selected)`;
    const isConflict = (target: ChangeItem) => target.group === 'conflicts';
    if (isConflict(item)) {
      const takeAction = (side: ConflictSide) => {
        const { label, blocker } = sideAction(item, side);
        return {
          label: `${label}…`,
          ...(blocker === null ? {} : { disabled: true, title: blocker }),
          onSelect: () => {
            setTaking({ item, side });
          },
        };
      };
      return [
        {
          label: labelOf('Mark as resolved', isConflict),
          onSelect: () => {
            toggleStage(item, targets);
          },
        },
        ...(targets.length > 1 ? [] : [takeAction('Head'), takeAction('Incoming')]),
      ];
    }
    const direction = stageDirection(item);
    const blocker = stashBlocker(targets, {
      hasCommits,
      hasConflicts: items.some(isConflict),
    });
    return [
      ...(direction === null
        ? []
        : [
            {
              label: labelOf(
                direction === 'stage' ? 'Stage' : 'Unstage',
                (target) => stageDirection(target) === direction,
              ),
              onSelect: () => {
                toggleStage(item, targets);
              },
            },
          ]),
      ...(targets.some(canDiscard)
        ? [
            {
              label: `${labelOf('Discard changes', canDiscard)}…`,
              onSelect: () => {
                requestDiscard(targets);
              },
            },
          ]
        : []),
      {
        label: `${labelOf('Stash changes', () => true)}…`,
        ...(blocker === null ? {} : { disabled: true, title: blocker }),
        onSelect: () => {
          requestStash(targets);
        },
      },
    ];
  };

  const menuActions = (item: ChangeItem) => {
    const targets = targetsOf(item);
    return [
      ...(writable ? writeActions(item) : []),
      ...(targets.length > 1
        ? [
            {
              label: `Copy paths (${String(targets.length)} selected)`,
              onSelect: () => {
                copyPaths(targets);
              },
            },
          ]
        : [
            {
              label: 'Compare with branch or revision…',
              ...compareAvailability(item, hasCommits),
              onSelect: () => {
                setComparing(item);
              },
            },
            ...itemActions.pathActions(item.path.replace(/\/$/, ''), item.isDirectory),
          ]),
    ];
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
          <PaneHeader
            title="Changes"
            detail={
              listQuery.data === undefined
                ? undefined
                : selection.length > 1
                  ? `${String(count)} · ${String(selection.length)} selected`
                  : String(count)
            }
          >
            {writable && !isBare && (
              <button
                type="button"
                title={keymap.describe(
                  'Restore changes discarded in the last 7 days',
                  'changes.restoreDiscarded',
                )}
                className="h-5 rounded-ui border border-border px-1.5 text-muted hover:bg-hover"
                onClick={() => {
                  runCommand('changes.restoreDiscarded');
                }}
              >
                Discarded…
              </button>
            )}
            <LayoutToggle />
          </PaneHeader>
          {isScoped(scope) && <ScopeBar repoId={repoId} scope={scope} />}
          {itemActions.failure !== null && (
            <DismissibleError error={itemActions.failure} onDismiss={itemActions.dismiss} />
          )}
          <StashNotices actions={stash} />
          {stash.dialogs}
          {writes.failure?.kind === 'change' && (
            <DismissibleError error={writes.failure.error} onDismiss={writes.dismissFailure} />
          )}
          {listQuery.error !== null && (
            <div className="p-pad">
              <StatusError error={listQuery.error} />
            </div>
          )}
          {listQuery.data !== undefined && count === 0 && (
            <p className="p-pad text-muted">{emptyText(scope, isBare)}</p>
          )}
          {count > 0 && (
            <ChangeList
              viewList
              rows={rows}
              selectedKey={selected?.key ?? null}
              selectedKeys={new Set(selection.map((item) => item.key))}
              expanded={expanded}
              dirtyPaths={dirtyPaths}
              ref={list}
              onToggleDirectory={toggleDirectory}
              onContextMenu={(item, position) => {
                setMenu({ item, ...position });
              }}
              onCopy={(item) => {
                copyPaths(targetsOf(item));
              }}
              {...(writable
                ? {
                    onToggleStage: (item: ChangeItem) => {
                      toggleStage(item, targetsOf(item));
                    },
                    onDiscard: (item: ChangeItem) => {
                      requestDiscard(targetsOf(item));
                    },
                    rowAction,
                    groupAction,
                  }
                : {})}
              onExtendSelection={(item) => {
                select(item, null, extendTo(shown, selected?.key ?? null, multi, item));
              }}
              onToggleSelection={(item) => {
                const next = toggleItem(shown, selected?.key ?? null, multi, item);
                select({ key: next.active }, null, next);
              }}
              onSelect={(item) => {
                select(item);
              }}
              onToggleUntracked={toggleUntracked}
            />
          )}
          {menu !== null && (
            <ContextMenu
              x={menu.x}
              y={menu.y}
              label={
                targetsOf(menu.item).length > 1
                  ? `${String(targetsOf(menu.item).length)} selected files`
                  : menu.item.path
              }
              onClose={closeMenu}
              actions={menuActions(menu.item)}
            />
          )}
          {writable && !isBare && savedDraft.failure !== null && (
            <CommitDraftNotice
              failure={savedDraft.failure}
              onRead={savedDraft.read}
              onStartNew={savedDraft.startNew}
            />
          )}
          {writable && !isBare && savedDraft.isLoaded && status.data !== undefined && (
            <CommitBox
              key={operation?.details?.incoming ?? undefined}
              repoId={repoId}
              branch={status.data.branch.head ?? null}
              head={status.data.branch.commit ?? null}
              operation={
                operation === null
                  ? null
                  : {
                      kind: operation.kind,
                      isRead: operation.details !== undefined,
                      message: operation.details?.message ?? null,
                      waiting: waitsToContinue(operation),
                    }
              }
              conflicts={groups.find((group) => group.id === 'conflicts')?.items.length ?? 0}
              template={messageHelp.data?.template ?? null}
              recentMessages={messageHelp.data?.recent ?? []}
              stagedCount={groups.find((group) => group.id === 'staged')?.items.length ?? 0}
              pending={writes.pending}
              failure={writes.failure?.kind === 'commit' ? writes.failure.error : null}
              onDismissFailure={writes.dismissFailure}
              onCommit={(branch, message, amends, onCommitted) => {
                const kind = status.data.operation;
                const seen = kind === null ? null : { operation: kind, stoppedAt: stoppedAt(operation) };
                writes.commit(branch, seen, message, amends, onCommitted);
              }}
              onUndoCommit={writes.undoCommit}
            />
          )}
          {writes.undoable !== null && (
            <UndoDiscardBar
              last={writes.undoable}
              pending={writes.pending}
              onUndo={writes.undo}
              onDismiss={writes.dismissUndo}
            />
          )}
          {discarding !== null && (
            <DiscardDialog
              paths={pathsOfAll(discarding)}
              dirtyPaths={dirtyPaths}
              onCancel={() => {
                setDiscarding(null);
                list.current?.focus();
              }}
              onConfirm={() => {
                leave(discarding);
                writes.discard(pathsOfAll(discarding));
                setDiscarding(null);
                list.current?.focus();
              }}
            />
          )}
          {writes.oversized !== null && writes.oversized.side !== null && (
            <ConfirmDialog
              title="Replace without undo?"
              confirmLabel="Replace without undo"
              destructive
              onCancel={() => {
                writes.dismissOversized();
                list.current?.focus();
              }}
              onConfirm={() => {
                const { paths, side } = writes.oversized ?? { paths: [], side: null };
                writes.dismissOversized();
                if (side !== null) {
                  writes.takeSide(paths, side, true);
                }
                list.current?.focus();
              }}
            >
              <ul className="max-h-40 overflow-auto font-mono text-small">
                {writes.oversized.paths.map((path) => (
                  <li key={path}>{path}</li>
                ))}
              </ul>
              <TooLargeToCopy size={writes.oversized} />
            </ConfirmDialog>
          )}
          {writes.oversized?.side === null && (
            <DiscardDialog
              paths={writes.oversized.paths}
              dirtyPaths={dirtyPaths}
              oversized={writes.oversized}
              onCancel={() => {
                writes.dismissOversized();
                list.current?.focus();
              }}
              onConfirm={() => {
                const { paths } = writes.oversized ?? { paths: [] };
                writes.dismissOversized();
                writes.discard(paths, true);
                list.current?.focus();
              }}
            />
          )}
          {writes.publishedCommit !== null && (
            <ConfirmDialog
              title={
                writes.publishedCommit.isUnreadable
                  ? 'Undo a commit that may be pushed?'
                  : 'Undo a pushed commit?'
              }
              confirmLabel="Undo the commit"
              destructive
              onCancel={writes.dismissPublishedCommit}
              onConfirm={() => {
                if (writes.publishedCommit !== null) {
                  writes.undoCommit(writes.publishedCommit.branch, writes.publishedCommit.commit, true);
                }
              }}
            >
              {writes.publishedCommit.isUnreadable ? (
                <UnreadableRemoteBranch name={writes.publishedCommit.remoteBranch} />
              ) : (
                <>
                  <p>
                    The commit <span className="font-mono">{writes.publishedCommit.commit.slice(0, 7)}</span>{' '}
                    is already on <span className="font-mono">{writes.publishedCommit.remoteBranch}</span>, so
                    others may have it.
                  </p>
                  <p className="text-muted">
                    Your branch and the remote one diverge when you commit again, and only a forced push
                    replaces the commit there. Its changes stay staged here.
                  </p>
                </>
              )}
            </ConfirmDialog>
          )}
          {writes.markedConflicts !== null && (
            <ConfirmDialog
              title="Conflict markers are left"
              confirmLabel="Mark as resolved"
              onCancel={() => {
                writes.dismissMarkedConflicts();
                list.current?.focus();
              }}
              onConfirm={() => {
                const { paths } = writes.markedConflicts ?? { paths: [] };
                writes.resolve(paths, true);
                list.current?.focus();
              }}
            >
              <p>
                These files still contain conflict markers (&lt;&lt;&lt;&lt;&lt;&lt;&lt; or
                &gt;&gt;&gt;&gt;&gt;&gt;&gt;):
              </p>
              <ul className="max-h-40 overflow-auto font-mono text-small">
                {writes.markedConflicts.marked.map((path) => (
                  <li key={path}>{path}</li>
                ))}
              </ul>
              <p className="text-muted">Marking them as resolved stages them with the markers.</p>
            </ConfirmDialog>
          )}
          {taking !== null && (
            <ConfirmDialog
              title={
                takingDeletes
                  ? `Delete ${taking.item.path}?`
                  : taking.side === 'Head'
                    ? `Use HEAD's version of ${taking.item.path}?`
                    : `Use the incoming version of ${taking.item.path}?`
              }
              confirmLabel={takingDeletes ? 'Delete' : 'Replace'}
              destructive
              onCancel={() => {
                setTaking(null);
                list.current?.focus();
              }}
              onConfirm={() => {
                const { item, side } = taking;
                setTaking(null);
                writes.takeSide([item.path], side);
                list.current?.focus();
              }}
            >
              <p className="text-muted">
                {operation?.kind === 'Rebase'
                  ? taking.side === 'Head'
                    ? 'HEAD is the commit the rebase builds on; the incoming version is the commit being applied.'
                    : 'The incoming version is the commit being applied; HEAD is the commit the rebase builds on.'
                  : operation?.kind === 'Revert'
                    ? 'HEAD is the current branch; the incoming version is the file without the reverted changes.'
                    : 'HEAD is the current branch; the incoming version is what is being merged in.'}{' '}
                {takingDeletes
                  ? `${taking.side === 'Head' ? 'HEAD' : 'The incoming version'} does not have the file, so it is deleted from the working tree`
                  : 'The file is replaced'}
                , and it stays a conflict until you mark it as resolved. You can undo this, but edits of it
                that are not saved are lost.
              </p>
            </ConfirmDialog>
          )}
          {writes.trustRequest !== null && (
            <WriteTrustDialog
              repoId={repoId}
              settings={writes.trustRequest.settings}
              onCancel={() => {
                writes.dismissTrustRequest();
                list.current?.focus();
              }}
              onTrusted={() => {
                const { retry } = writes.trustRequest ?? { retry: () => undefined };
                writes.dismissTrustRequest();
                retry();
                list.current?.focus();
              }}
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
        opened === null ? (
          <RepositoryOverview
            repoId={repoId}
            showCommits
            hint={shown.length > 0 ? 'Select a file to see its changes.' : null}
          />
        ) : opened.isDirectory ? (
          <div className="flex flex-1 items-center justify-center bg-bg text-muted">
            Untracked directory {opened.path}. Its files are listed under it.
          </div>
        ) : (
          <ChangeDiff
            key={opened.key}
            repoId={repoId}
            item={opened}
            hasCommits={hasCommits}
            entry={entry?.key === opened.key ? entry.at : null}
            onNavigateFile={navigateFile}
            {...(writable
              ? {
                  lineStaging: { pending: writes.pending, onApply: writes.stageLines },
                  resolving: {
                    pending: writes.pending,
                    onResolve: (path) => {
                      writes.resolve([path]);
                    },
                    onTake: (side) => {
                      setTaking({ item: opened, side });
                    },
                  },
                }
              : {})}
          />
        )
      }
    />
  );
}
