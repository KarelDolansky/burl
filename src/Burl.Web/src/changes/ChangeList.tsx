import { useVirtualizer } from '@tanstack/react-virtual';
import { useMemo, useRef, type KeyboardEvent } from 'react';
import { ChangeBadge } from './ChangeBadge';
import type { ChangeItem } from './changeGroups';
import { visibleItems, type ChangeRow } from './changeRows';

const rowHeight = 22;
const indent = 12;

/**
 * Grouped, virtualised list of changed paths, flat or as a directory tree. Arrow keys, Home and End move the
 * selection through the paths shown.
 */
export function ChangeList({
  rows,
  selectedKey,
  expanded,
  onSelect,
  onToggleDirectory,
}: {
  rows: ChangeRow[];
  selectedKey: string | null;
  /** Untracked directories whose files are listed. */
  expanded: ReadonlySet<string>;
  onSelect: (item: ChangeItem) => void;
  /** Collapses or expands a directory of the tree, by row key. */
  onToggleDirectory: (key: string) => void;
}) {
  const items = useMemo(() => visibleItems(rows), [rows]);
  const scroller = useRef<HTMLDivElement>(null);
  const virtualizer = useVirtualizer({
    count: rows.length,
    getScrollElement: () => scroller.current,
    estimateSize: () => rowHeight,
    overscan: 12,
  });

  const move = (target: ChangeItem | undefined) => {
    if (target === undefined) {
      return;
    }
    onSelect(target);
    const rowIndex = rows.findIndex((row) => row.kind === 'item' && row.item.key === target.key);
    virtualizer.scrollToIndex(rowIndex, { align: 'auto' });
  };

  const onKeyDown = (event: KeyboardEvent) => {
    const current = items.findIndex((item) => item.key === selectedKey);
    const targets: Record<string, number> = {
      ArrowDown: current + 1,
      ArrowUp: current < 0 ? items.length - 1 : current - 1,
      j: current + 1,
      k: current < 0 ? items.length - 1 : current - 1,
      Home: 0,
      End: items.length - 1,
    };
    const target = targets[event.key];
    if (target !== undefined) {
      event.preventDefault();
      move(items[Math.max(0, Math.min(target, items.length - 1))]);
    }
  };

  return (
    <div
      ref={scroller}
      role="listbox"
      aria-label="Changed files"
      aria-activedescendant={selectedKey === null ? undefined : `change-${selectedKey}`}
      tabIndex={0}
      className="min-h-0 flex-1 overflow-y-auto bg-panel outline-none focus-visible:outline-2"
      onKeyDown={onKeyDown}
    >
      <div className="relative w-full" style={{ height: virtualizer.getTotalSize() }}>
        {virtualizer.getVirtualItems().map((virtual) => {
          const row = rows[virtual.index];
          if (row === undefined) {
            return null;
          }
          const style = { height: rowHeight, transform: `translateY(${String(virtual.start)}px)` };
          if (row.kind === 'group') {
            return (
              <div
                key={`group-${row.group.id}`}
                role="presentation"
                style={style}
                className="absolute top-0 left-0 flex w-full items-center gap-2 px-pad text-small font-semibold tracking-[0.04em] text-muted uppercase"
              >
                {row.group.label}
                <span className="font-mono font-normal">{row.group.items.length}</span>
              </div>
            );
          }
          if (row.kind === 'directory') {
            return (
              <div
                key={row.key}
                role="presentation"
                style={style}
                className="absolute top-0 left-0 flex w-full items-center"
              >
                <button
                  type="button"
                  aria-expanded={!row.collapsed}
                  title={row.path}
                  className="flex h-full min-w-0 flex-1 items-center gap-1 px-pad text-left hover:bg-hover"
                  style={{ paddingLeft: `calc(var(--pad) + ${String(row.depth * indent)}px)` }}
                  onClick={() => {
                    onToggleDirectory(row.key);
                  }}
                >
                  <span aria-hidden="true" className="inline-block w-2 shrink-0 text-muted">
                    {row.collapsed ? '▸' : '▾'}
                  </span>
                  <span className="truncate">{row.name}</span>
                  <span className="font-mono text-small text-muted">{row.count}</span>
                </button>
              </div>
            );
          }
          const { item, name, detail, depth } = row;
          const selected = item.key === selectedKey;
          return (
            <div
              key={item.key}
              id={`change-${item.key}`}
              role="option"
              aria-selected={selected}
              aria-expanded={item.isDirectory ? expanded.has(item.path) : undefined}
              title={item.originalPath === null ? item.path : `${item.originalPath} → ${item.path}`}
              style={{ ...style, paddingLeft: `calc(var(--pad) + ${String(depth * indent)}px)` }}
              className={`absolute top-0 left-0 flex w-full cursor-default items-center gap-2 px-pad ${
                selected ? 'bg-select' : 'hover:bg-hover'
              }`}
              onClick={() => {
                scroller.current?.focus({ preventScroll: true });
                onSelect(item);
              }}
            >
              <ChangeBadge type={item.type} />
              <span className="shrink-0">
                {item.isDirectory && (
                  <span aria-hidden="true" className="mr-1 inline-block w-2 text-muted">
                    {expanded.has(item.path) ? '▾' : '▸'}
                  </span>
                )}
                {name}
                {item.isDirectory ? '/' : ''}
              </span>
              <span className="truncate text-muted">{detail}</span>
            </div>
          );
        })}
      </div>
    </div>
  );
}
