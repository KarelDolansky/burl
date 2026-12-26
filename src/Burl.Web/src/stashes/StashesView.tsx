import { useQuery } from '@tanstack/react-query';
import { useCallback, useRef, useState, type KeyboardEvent } from 'react';
import { useNavigate, useParams, useSearchParams } from 'react-router';
import { fetchStashes, type StashEntry } from '../api/branches';
import { queryKeys } from '../api/queryKeys';
import { listRepositories } from '../api/repositories';
import { CommitFileDiff } from '../history/CommitFileDiff';
import { absoluteTime, relativeTime } from '../history/relativeTime';
import { chordOf } from '../keyboard/chords';
import { useKeymap } from '../keyboard/useCommand';
import { ContextMenu, type MenuAction } from '../ui/ContextMenu';
import { DismissibleError } from '../ui/DismissibleError';
import { ErrorMessage } from '../ui/ErrorMessage';
import { listMoveTarget } from '../ui/listKeys';
import { useCopyText } from '../ui/useCopyText';
import { PaneHeader } from '../ui/PaneHeader';
import { onSingleClick } from '../ui/singleClick';
import { SplitPane } from '../ui/SplitPane';
import { StashDetail, type StashPart } from './StashDetail';
import { StashNotices } from './StashNotices';
import { useRepositoryAccess } from '../app/repositoryAccess';
import { useNow } from '../ui/useNow';
import { useSelectionAhead } from '../ui/useSelectionAhead';
import { useViewList } from '../workspace/viewFocus';
import { useStashActions } from './useStashActions';

function StashList({
  stashes,
  selectedId: shownId,
  now,
  onSelect,
  actionsOf,
  listRef,
}: {
  stashes: readonly StashEntry[];
  selectedId: string | null;
  now: Date;
  onSelect: (id: string) => void;
  /** The context menu of a stash; absent where stashes cannot be changed. */
  actionsOf?: (stash: StashEntry) => MenuAction[];
  listRef: React.RefObject<HTMLDivElement | null>;
}) {
  const list = listRef;
  useViewList(list);
  const [menu, setMenu] = useState<{ stash: StashEntry; x: number; y: number } | null>(null);
  const keymap = useKeymap();
  const clipboard = useCopyText();
  const { ahead, move } = useSelectionAhead(shownId, onSelect);
  const selectedId = ahead ?? shownId;

  const onKeyDown = (event: KeyboardEvent) => {
    const index = stashes.findIndex((stash) => stash.commit.id === selectedId);
    const selected = stashes[index];
    if (
      selected !== undefined &&
      actionsOf !== undefined &&
      (event.key === 'ContextMenu' || (event.key === 'F10' && event.shiftKey))
    ) {
      const element = document.getElementById(`stash-${selected.commit.id}`);
      if (element !== null) {
        event.preventDefault();
        const bounds = element.getBoundingClientRect();
        setMenu({ stash: selected, x: bounds.left + 24, y: bounds.bottom });
      }
      return;
    }
    if (selected !== undefined && keymap.isPressed('list.copy', chordOf(event.nativeEvent))) {
      event.preventDefault();
      clipboard.copy(selected.commit.id);
      return;
    }
    const target = listMoveTarget(event, index, stashes.length);
    const stash = target === null ? undefined : stashes[target];
    if (stash !== undefined) {
      event.preventDefault();
      move(stash.commit.id);
    }
  };

  return (
    <>
      {clipboard.failure !== null && (
        <DismissibleError error={clipboard.failure} onDismiss={clipboard.dismiss} />
      )}
      <div
        ref={list}
        role="listbox"
        aria-label="Stashes"
        data-view-list
        aria-activedescendant={selectedId === null ? undefined : `stash-${selectedId}`}
        tabIndex={0}
        className="min-h-0 flex-1 overflow-y-auto bg-panel outline-none focus-visible:outline-2"
        onKeyDown={onKeyDown}
      >
        {stashes.map((stash) => {
          const date = new Date(stash.commit.authorDate);
          const selected = stash.commit.id === selectedId;
          return (
            <div
              key={stash.commit.id}
              id={`stash-${stash.commit.id}`}
              role="option"
              aria-label={`${stash.name} ${stash.message}`}
              aria-selected={selected}
              className={`flex h-row cursor-default items-center gap-3 px-pad ${selected ? 'bg-select' : 'hover:bg-hover'}`}
              onClick={() => {
                list.current?.focus({ preventScroll: true });
                move(stash.commit.id);
              }}
              onContextMenu={(event) => {
                event.preventDefault();
                list.current?.focus({ preventScroll: true });
                move(stash.commit.id);
                setMenu({ stash, x: event.clientX, y: event.clientY });
              }}
            >
              <span
                className={`w-[7.3em] shrink-0 font-mono text-small ${stash.isListed ? 'text-muted' : 'text-status-fail'}`}
              >
                {stash.name}
              </span>
              <span className="min-w-0 flex-1 truncate">{stash.message}</span>
              {stash.untrackedCommit !== null && (
                <span
                  title="Includes untracked files"
                  className="shrink-0 rounded-full border border-border bg-panel-2 px-1 text-[11px] text-muted"
                >
                  untracked
                </span>
              )}
              <span className="w-[7.7em] shrink-0 text-right text-muted" title={absoluteTime(date)}>
                {relativeTime(date, now)}
              </span>
            </div>
          );
        })}
      </div>
      {menu !== null && actionsOf !== undefined && (
        <ContextMenu
          x={menu.x}
          y={menu.y}
          label={`Actions of ${menu.stash.name}`}
          actions={actionsOf(menu.stash)}
          onClose={() => {
            setMenu(null);
            list.current?.focus({ preventScroll: true });
          }}
        />
      )}
    </>
  );
}

/**
 * Stashes view (section 5): the stashes, newest first, and the detail of the selected one (`?stash=`, its commit id)
 * with its changes and untracked files. A file's diff (`?part=&file=`) takes the place of the list.
 */
export function StashesView() {
  const { repoId = '' } = useParams();
  const navigate = useNavigate();
  const [search, setSearch] = useSearchParams();
  const stashes = useQuery({
    queryKey: queryKeys.stashes(repoId),
    queryFn: ({ signal }) => fetchStashes(repoId, signal),
  });
  const now = useNow();
  const selectedId = search.get('stash');
  const selected = stashes.data?.find((stash) => stash.commit.id === selectedId);
  const part: StashPart = search.get('part') === 'untracked' ? 'untracked' : 'changes';
  const openedPath = selected === undefined ? null : search.get('file');
  const openedCommit =
    selected === undefined ? null : part === 'untracked' ? selected.untrackedCommit : selected.commit.id;
  const repositories = useQuery({ queryKey: queryKeys.repositories, queryFn: listRepositories });
  const hasWorkingTree =
    (repositories.data?.find((repository) => repository.id === repoId)?.workingTree ?? null) !== null;
  const list = useRef<HTMLDivElement>(null);
  const focusList = useCallback(() => {
    list.current?.focus({ preventScroll: true });
  }, []);
  const actions = useStashActions(repoId, 'stashes', focusList);
  const { writable } = useRepositoryAccess();
  const noWorkingTree = hasWorkingTree ? undefined : 'A bare repository has no working tree';
  const unlisted = stashes.data?.filter((stash) => !stash.isListed) ?? [];
  const actionsOf = (stash: StashEntry): MenuAction[] =>
    stash.isListed
      ? actionsOfListed(stash)
      : [
          {
            label: 'Add to the list',
            onSelect: () => {
              actions.addToList([stash]);
            },
          },
        ];
  const actionsOfListed = (stash: StashEntry): MenuAction[] => [
    {
      label: 'Apply',
      disabled: !hasWorkingTree,
      ...(noWorkingTree === undefined ? {} : { title: noWorkingTree }),
      onSelect: () => {
        actions.apply(stash);
      },
    },
    {
      label: 'Pop',
      disabled: !hasWorkingTree,
      ...(noWorkingTree === undefined ? {} : { title: noWorkingTree }),
      onSelect: () => {
        actions.pop(stash);
      },
    },
    {
      label: 'Drop…',
      onSelect: () => {
        actions.drop(stash);
      },
    },
  ];

  const select = (id: string) => {
    setSearch(
      (previous) => {
        const next = new URLSearchParams(previous);
        next.set('stash', id);
        next.delete('part');
        next.delete('file');
        return next;
      },
      { replace: true, flushSync: true },
    );
  };

  const openFile = (nextPart: StashPart, path: string | null) => {
    setSearch(
      (previous) => {
        const next = new URLSearchParams(previous);
        if (path === null) {
          next.delete('part');
          next.delete('file');
        } else {
          next.set('part', nextPart);
          next.set('file', path);
        }
        return next;
      },
      { replace: openedPath !== null && path !== null },
    );
  };

  return (
    <SplitPane
      storageKey="burl.stashes.detailWidth"
      defaultWidth={380}
      fixed="right"
      left={
        openedCommit !== null && openedPath !== null ? (
          <CommitFileDiff
            repoId={repoId}
            commitId={openedCommit}
            path={openedPath}
            backLabel="Back to the stashes"
            onOpen={(path) => {
              openFile(part, path);
            }}
            onClose={() => {
              openFile(part, null);
            }}
          />
        ) : (
          <>
            <PaneHeader
              title="Stashes"
              detail={stashes.data === undefined ? undefined : String(stashes.data.length)}
            >
              {writable && (
                <button
                  type="button"
                  className="rounded-ui border border-border px-2 hover:bg-hover disabled:text-muted"
                  disabled={!hasWorkingTree || actions.pending}
                  title={noWorkingTree}
                  onClick={actions.stashChanges}
                >
                  Stash changes…
                </button>
              )}
            </PaneHeader>
            <StashNotices actions={actions} />
            {actions.dialogs}
            {stashes.error !== null && (
              <div className="p-pad">
                <ErrorMessage error={stashes.error} />
              </div>
            )}
            {unlisted.length > 0 && (
              <section
                aria-label="Stashes that git does not list"
                className="flex flex-wrap items-center gap-2 border-b border-border bg-panel-2 p-pad"
              >
                <p className="min-w-0 flex-1">
                  <span className="font-semibold">
                    git does not list{' '}
                    {unlisted.length === 1 ? 'a stash' : `${String(unlisted.length)} stashes`} any more.
                  </span>{' '}
                  <span className="text-muted">
                    The computer probably lost power before the list was on the disk. The changes are all
                    there: add {unlisted.length === 1 ? 'it' : 'them'} to the list to use{' '}
                    {unlisted.length === 1 ? 'it' : 'them'} again.
                  </span>
                </p>
                {writable && (
                  <button
                    type="button"
                    className="rounded-ui border border-border px-2 text-small hover:bg-hover disabled:text-muted"
                    disabled={actions.pending}
                    onClick={onSingleClick(() => {
                      actions.addToList(unlisted);
                    })}
                  >
                    Add to the list
                  </button>
                )}
              </section>
            )}
            {stashes.data?.length === 0 && <p className="p-pad text-muted">No stashes.</p>}
            {stashes.data !== undefined && stashes.data.length > 0 && (
              <StashList
                stashes={stashes.data}
                selectedId={selectedId}
                now={now}
                onSelect={select}
                {...(writable ? { actionsOf } : {})}
                listRef={list}
              />
            )}
          </>
        )
      }
      right={
        selected === undefined ? (
          <div className="flex flex-1 items-center justify-center bg-bg text-muted">
            Select a stash to see its changes.
          </div>
        ) : (
          <StashDetail
            key={selected.commit.id}
            repoId={repoId}
            stash={selected}
            opened={openedPath === null ? null : { part, path: openedPath }}
            onOpenFile={openFile}
            onSelectCommit={(id) => {
              void navigate(`/repo/${repoId}/history?${new URLSearchParams({ commit: id }).toString()}`);
            }}
            actions={writable ? actionsOf(selected) : []}
          />
        )
      }
    />
  );
}
