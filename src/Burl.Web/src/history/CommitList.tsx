import { useVirtualizer } from '@tanstack/react-virtual';
import {
  useEffect,
  useImperativeHandle,
  useRef,
  useState,
  type KeyboardEvent,
  type ReactNode,
  type Ref,
} from 'react';
import { useRemeasure, useRowHeight } from '../ui/rowHeight';
import type { CommitSummary } from '../api/history';
import { chordOf } from '../keyboard/chords';
import { useKeymap } from '../keyboard/useCommand';
import { ContextMenu, type MenuAction } from '../ui/ContextMenu';
import { DismissibleError } from '../ui/DismissibleError';
import { listMoveTarget } from '../ui/listKeys';
import { useCopyText } from '../ui/useCopyText';
import { useSelectionAhead } from '../ui/useSelectionAhead';
import { useViewList } from '../workspace/viewFocus';
import { AuthorBadge } from './AuthorBadge';
import { CommitGraph } from './CommitGraph';
import type { GraphRow } from './graphGeometry';
import type { MorePages } from './morePages';
import { RefLabelRow } from './RefLabelChip';
import type { RefLabel } from './refLabels';
import { absoluteTime, relativeTime } from './relativeTime';
import { visibleText } from '../ui/visibleText';

export interface CommitListHandle {
  focus: () => void;
}

/** Rows before the end of the loaded commits at which the next page is requested. */
const loadAhead = 40;

/**
 * Virtualised commit list: graph, subject with ref labels, author, relative date (absolute in the tooltip) and short
 * id. Arrow keys, J/K, Page Up/Down, Home and End move the selection; scrolling near the end loads the next page.
 * `Ctrl+C` copies the selected commit's id; its context menu (right click, the context menu key or Shift+F10) also
 * copies the subject.
 */
export function CommitList({
  ref,
  viewList = false,
  commits,
  graph,
  lanes,
  labels,
  selectedId: shownId,
  more,
  onLoadMore,
  onSelect,
  now,
  commitActions,
  commitStatus,
  onVisibleRange,
}: {
  ref?: Ref<CommitListHandle>;
  /** It is the main list of its view, which gets the focus when a shortcut opens the view. */
  viewList?: boolean;
  commits: readonly CommitSummary[];
  /** One row per commit, or null when the list has no graph. */
  graph: readonly GraphRow[] | null;
  /** Lanes the graph column has room for. */
  lanes: number;
  labels: ReadonlyMap<string, RefLabel[]>;
  selectedId: string | null;
  /** What follows `commits`; a page that failed is loaded again only when the user asks for it. */
  more: MorePages;
  onLoadMore: () => void;
  onSelect: (commit: CommitSummary) => void;
  now: Date;
  /** More actions of a commit's context menu, after the copy actions. */
  commitActions?: (commit: CommitSummary) => MenuAction[];
  /** A status column before the author (the checks on GitHub); none when not given. */
  commitStatus?: ((commit: CommitSummary) => ReactNode) | undefined;
  /** Called with the indexes of the first and last rendered commit whenever they change. */
  onVisibleRange?: (first: number, last: number) => void;
}) {
  const { ahead, move } = useSelectionAhead(shownId, onSelect);
  const selectedId = ahead?.id ?? shownId;
  const scroller = useRef<HTMLDivElement>(null);
  useViewList(scroller, viewList);
  const keymap = useKeymap();
  const clipboard = useCopyText();
  const [menu, setMenu] = useState<{ commit: CommitSummary; x: number; y: number } | null>(null);
  useImperativeHandle(ref, () => ({
    focus: () => {
      scroller.current?.focus({ preventScroll: true });
    },
  }));
  const rowHeight = useRowHeight();
  const virtualizer = useVirtualizer({
    count: commits.length + (more === 'none' ? 0 : 1),
    getScrollElement: () => scroller.current,
    estimateSize: () => rowHeight,
    overscan: 16,
  });
  useRemeasure(virtualizer, rowHeight);
  const virtualItems = virtualizer.getVirtualItems();
  const firstIndex = virtualItems[0]?.index ?? 0;
  const lastIndex = virtualItems.at(-1)?.index ?? -1;

  useEffect(() => {
    onVisibleRange?.(firstIndex, Math.min(lastIndex, commits.length - 1));
  }, [onVisibleRange, firstIndex, lastIndex, commits.length]);

  useEffect(() => {
    if (more === 'available' && lastIndex >= commits.length - loadAhead) {
      onLoadMore();
    }
  }, [more, lastIndex, commits.length, onLoadMore]);

  const pageSize = Math.max(
    1,
    Math.floor((scroller.current?.clientHeight ?? rowHeight * 20) / rowHeight) - 1,
  );

  const onKeyDown = (event: KeyboardEvent) => {
    const current = commits.findIndex((commit) => commit.id === selectedId);
    const selected = commits[current];
    if (selected !== undefined && keymap.isPressed('list.copy', chordOf(event.nativeEvent))) {
      event.preventDefault();
      clipboard.copy(selected.id);
      return;
    }
    if (selected !== undefined && (event.key === 'ContextMenu' || (event.key === 'F10' && event.shiftKey))) {
      const row = document.getElementById(`commit-${selected.id}`);
      if (row !== null) {
        event.preventDefault();
        const bounds = row.getBoundingClientRect();
        setMenu({ commit: selected, x: bounds.left + 24, y: bounds.bottom });
      }
      return;
    }
    const target = listMoveTarget(event, current, commits.length, pageSize);
    const commit = target === null ? undefined : commits[target];
    if (target !== null && commit !== undefined) {
      event.preventDefault();
      move(commit);
      virtualizer.scrollToIndex(target, { align: 'auto' });
    }
  };

  return (
    <>
      {clipboard.failure !== null && (
        <DismissibleError error={clipboard.failure} onDismiss={clipboard.dismiss} />
      )}
      <div
        ref={scroller}
        role="listbox"
        aria-label="Commits"
        data-view-list={viewList ? '' : undefined}
        aria-activedescendant={selectedId === null ? undefined : `commit-${selectedId}`}
        tabIndex={0}
        className="@container min-h-0 flex-1 overflow-y-auto bg-panel outline-none focus-visible:outline-2"
        onKeyDown={onKeyDown}
      >
        <div className="relative w-full" style={{ height: virtualizer.getTotalSize() }}>
          {virtualItems.map((virtual) => {
            const style = { height: rowHeight, transform: `translateY(${String(virtual.start)}px)` };
            const commit = commits[virtual.index];
            if (commit === undefined) {
              return (
                <div
                  key="more"
                  role="presentation"
                  style={style}
                  className="absolute top-0 left-0 flex w-full items-center gap-2 px-pad text-small text-muted"
                >
                  {more === 'failed' ? (
                    <>
                      More commits could not be loaded.
                      <button
                        type="button"
                        className="rounded-ui border border-border bg-panel-2 px-2 text-text hover:bg-hover"
                        onClick={onLoadMore}
                      >
                        Retry
                      </button>
                    </>
                  ) : (
                    `Loading ${commits.length === 0 ? '' : 'more '}commits…`
                  )}
                </div>
              );
            }
            const selected = commit.id === selectedId;
            const row = graph?.[virtual.index];
            const refLabels = labels.get(commit.id);
            const date = new Date(commit.authorDate);
            return (
              <div
                key={commit.id}
                id={`commit-${commit.id}`}
                role="option"
                aria-selected={selected}
                style={style}
                className={`absolute top-0 left-0 flex w-full cursor-default items-center gap-2 pr-pad ${
                  selected ? 'bg-select' : 'hover:bg-hover'
                } ${row === undefined ? 'pl-pad' : 'pl-1'}`}
                onClick={() => {
                  scroller.current?.focus({ preventScroll: true });
                  move(commit);
                }}
                onContextMenu={(event) => {
                  event.preventDefault();
                  scroller.current?.focus({ preventScroll: true });
                  move(commit);
                  setMenu({ commit, x: event.clientX, y: event.clientY });
                }}
              >
                {row !== undefined && (
                  <CommitGraph row={row} lanes={lanes} height={rowHeight} merge={commit.parents.length > 1} />
                )}
                <span className="flex min-w-0 flex-1 items-center gap-1 overflow-hidden">
                  <span
                    className={`min-w-0 flex-1 truncate ${commit.parents.length > 1 ? 'text-muted' : ''}`}
                    title={commit.subject}
                  >
                    {commit.subject}
                  </span>
                  {refLabels !== undefined && <RefLabelRow labels={refLabels} />}
                </span>
                {commitStatus !== undefined && (
                  <span className="flex w-4 shrink-0 justify-center">{commitStatus(commit)}</span>
                )}
                <span
                  className="flex w-[12em] shrink-0 items-center gap-[0.4em] @max-[44em]:w-auto"
                  title={visibleText(`${commit.authorName} <${commit.authorEmail}>`)}
                >
                  <AuthorBadge name={commit.authorName} email={commit.authorEmail} />
                  <span className="truncate text-muted @max-[44em]:sr-only">
                    {visibleText(commit.authorName)}
                  </span>
                </span>
                <span
                  className="w-[5.6em] shrink-0 truncate text-right text-muted @max-[24em]:hidden"
                  title={absoluteTime(date)}
                >
                  {relativeTime(date, now)}
                </span>
                <span className="w-[7ch] shrink-0 font-mono text-small text-muted @max-[32em]:hidden">
                  {commit.id.slice(0, 7)}
                </span>
              </div>
            );
          })}
        </div>
      </div>
      {menu !== null && (
        <ContextMenu
          x={menu.x}
          y={menu.y}
          label={`Commit ${menu.commit.id.slice(0, 7)}`}
          actions={[
            {
              label: 'Copy commit id',
              onSelect: () => {
                clipboard.copy(menu.commit.id);
              },
            },
            {
              label: 'Copy subject',
              onSelect: () => {
                clipboard.copy(menu.commit.subject);
              },
            },
            ...(commitActions?.(menu.commit) ?? []),
          ]}
          onClose={() => {
            setMenu(null);
            scroller.current?.focus({ preventScroll: true });
          }}
        />
      )}
    </>
  );
}
