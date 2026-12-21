import { useVirtualizer } from '@tanstack/react-virtual';
import { useEffect, useImperativeHandle, useRef, type KeyboardEvent, type Ref } from 'react';
import type { CommitSummary } from '../api/history';
import { CommitGraph } from './CommitGraph';
import type { GraphRow } from './graphGeometry';
import { RefLabelChip } from './RefLabelChip';
import type { RefLabel } from './refLabels';
import { absoluteTime, relativeTime } from './relativeTime';

export interface CommitListHandle {
  focus: () => void;
}

const rowHeight = 22;
/** Rows before the end of the loaded commits at which the next page is requested. */
const loadAhead = 40;

/**
 * Virtualised commit list: graph, subject with ref labels, author, relative date (absolute in the tooltip) and short
 * id. Arrow keys, j/k, Page Up/Down, Home and End move the selection; scrolling near the end loads the next page.
 */
export function CommitList({
  ref,
  commits,
  graph,
  lanes,
  labels,
  selectedId,
  hasMore,
  loadingMore,
  onLoadMore,
  onSelect,
  now,
}: {
  ref?: Ref<CommitListHandle>;
  commits: readonly CommitSummary[];
  /** One row per commit, or null when the list has no graph. */
  graph: readonly GraphRow[] | null;
  /** Lanes the graph column has room for. */
  lanes: number;
  labels: ReadonlyMap<string, RefLabel[]>;
  selectedId: string | null;
  hasMore: boolean;
  loadingMore: boolean;
  onLoadMore: () => void;
  onSelect: (commit: CommitSummary) => void;
  now: Date;
}) {
  const scroller = useRef<HTMLDivElement>(null);
  useImperativeHandle(ref, () => ({
    focus: () => {
      scroller.current?.focus({ preventScroll: true });
    },
  }));
  const virtualizer = useVirtualizer({
    count: commits.length + (hasMore ? 1 : 0),
    getScrollElement: () => scroller.current,
    estimateSize: () => rowHeight,
    overscan: 16,
  });
  const virtualItems = virtualizer.getVirtualItems();
  const lastIndex = virtualItems.at(-1)?.index ?? -1;

  useEffect(() => {
    if (hasMore && !loadingMore && lastIndex >= commits.length - loadAhead) {
      onLoadMore();
    }
  }, [hasMore, loadingMore, lastIndex, commits.length, onLoadMore]);

  const pageSize = Math.max(
    1,
    Math.floor((scroller.current?.clientHeight ?? rowHeight * 20) / rowHeight) - 1,
  );

  const onKeyDown = (event: KeyboardEvent) => {
    const current = commits.findIndex((commit) => commit.id === selectedId);
    const targets: Record<string, number> = {
      ArrowDown: current + 1,
      ArrowUp: current < 0 ? 0 : current - 1,
      j: current + 1,
      k: current < 0 ? 0 : current - 1,
      PageDown: current + pageSize,
      PageUp: current - pageSize,
      Home: 0,
      End: commits.length - 1,
    };
    const target = targets[event.key];
    if (target === undefined || event.ctrlKey || event.altKey || event.metaKey) {
      return;
    }
    event.preventDefault();
    const index = Math.max(0, Math.min(target, commits.length - 1));
    const commit = commits[index];
    if (commit !== undefined) {
      onSelect(commit);
      virtualizer.scrollToIndex(index, { align: 'auto' });
    }
  };

  return (
    <div
      ref={scroller}
      role="listbox"
      aria-label="Commits"
      aria-activedescendant={selectedId === null ? undefined : `commit-${selectedId}`}
      tabIndex={0}
      className="min-h-0 flex-1 overflow-y-auto bg-panel outline-none focus-visible:outline-2"
      onKeyDown={onKeyDown}
    >
      <div className="relative w-full" style={{ height: virtualizer.getTotalSize() }}>
        {virtualItems.map((virtual) => {
          const style = { height: rowHeight, transform: `translateY(${String(virtual.start)}px)` };
          const commit = commits[virtual.index];
          if (commit === undefined) {
            return (
              <div
                key="loading"
                role="presentation"
                style={style}
                className="absolute top-0 left-0 flex w-full items-center px-pad text-small text-muted"
              >
                Loading more commits…
              </div>
            );
          }
          const selected = commit.id === selectedId;
          const row = graph?.[virtual.index];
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
                onSelect(commit);
              }}
            >
              {row !== undefined && (
                <CommitGraph row={row} lanes={lanes} height={rowHeight} merge={commit.parents.length > 1} />
              )}
              <span className="flex min-w-0 flex-1 items-center gap-1 overflow-hidden">
                {labels.get(commit.id)?.map((label) => (
                  <RefLabelChip key={label.key} label={label} />
                ))}
                <span className="truncate" title={commit.subject}>
                  {commit.subject}
                </span>
              </span>
              <span
                className="w-32 shrink-0 truncate text-muted"
                title={`${commit.authorName} <${commit.authorEmail}>`}
              >
                {commit.authorName}
              </span>
              <span className="w-16 shrink-0 truncate text-right text-muted" title={absoluteTime(date)}>
                {relativeTime(date, now)}
              </span>
              <span className="w-[7ch] shrink-0 font-mono text-small text-muted">
                {commit.id.slice(0, 7)}
              </span>
            </div>
          );
        })}
      </div>
    </div>
  );
}
