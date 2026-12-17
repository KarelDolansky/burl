import { useVirtualizer } from '@tanstack/react-virtual';
import { useEffect, useRef, type KeyboardEvent } from 'react';
import type { TreeEntry } from '../api/files';
import { parentOf, type TreeRow } from './treeRows';

const rowHeight = 22;
const indent = 12;

function kindLabel(entry: TreeEntry): string | null {
  switch (entry.kind) {
    case 'Symlink':
      return 'link';
    case 'Submodule':
      return 'submodule';
    case 'Executable':
      return 'exec';
    default:
      return null;
  }
}

/**
 * Virtualised file tree of one revision. Up and Down (or J and K), Home and End move the selection; Right opens a
 * directory or moves into it, Left closes it or moves to its parent; Enter or a click opens and closes directories.
 */
export function FileTree({
  rows,
  selectedPath,
  onSelect,
  onToggle,
}: {
  rows: TreeRow[];
  selectedPath: string | null;
  /** Selects an entry; files open in the panel. */
  onSelect: (entry: TreeEntry) => void;
  /** Opens or closes a directory. */
  onToggle: (path: string) => void;
}) {
  const scroller = useRef<HTMLDivElement>(null);
  const virtualizer = useVirtualizer({
    count: rows.length,
    getScrollElement: () => scroller.current,
    estimateSize: () => rowHeight,
    overscan: 12,
  });
  const current = rows.findIndex((row) => row.entry.path === selectedPath);

  useEffect(() => {
    if (current >= 0) {
      virtualizer.scrollToIndex(current, { align: 'auto' });
    }
  }, [current, virtualizer]);

  const onKeyDown = (event: KeyboardEvent) => {
    const row = rows[current];
    const move = (index: number) => {
      const target = rows[Math.max(0, Math.min(index, rows.length - 1))];
      if (target !== undefined) {
        event.preventDefault();
        onSelect(target.entry);
      }
    };
    switch (event.key) {
      case 'ArrowDown':
      case 'j':
        move(current + 1);
        return;
      case 'ArrowUp':
      case 'k':
        move(current < 0 ? rows.length - 1 : current - 1);
        return;
      case 'Home':
        move(0);
        return;
      case 'End':
        move(rows.length - 1);
        return;
      case 'ArrowRight':
        if (row?.entry.kind === 'Directory') {
          event.preventDefault();
          if (row.expanded) {
            move(current + 1);
          } else {
            onToggle(row.entry.path);
          }
        }
        return;
      case 'ArrowLeft':
        if (row === undefined) {
          return;
        }
        event.preventDefault();
        if (row.expanded) {
          onToggle(row.entry.path);
        } else {
          const parent = rows.findIndex((candidate) => candidate.entry.path === parentOf(row.entry.path));
          if (parent >= 0) {
            move(parent);
          }
        }
        return;
      case 'Enter':
        if (row?.entry.kind === 'Directory') {
          event.preventDefault();
          onToggle(row.entry.path);
        }
        return;
    }
  };

  return (
    <div
      ref={scroller}
      role="tree"
      aria-label="Files"
      aria-activedescendant={current < 0 ? undefined : `tree-${String(current)}`}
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
          const { entry, depth, expanded, loading } = row;
          const selected = virtual.index === current;
          const directory = entry.kind === 'Directory';
          const kind = kindLabel(entry);
          return (
            <div
              key={entry.path}
              id={`tree-${String(virtual.index)}`}
              role="treeitem"
              aria-level={depth + 1}
              aria-selected={selected}
              aria-expanded={directory ? expanded : undefined}
              aria-busy={loading || undefined}
              title={entry.path}
              style={{
                height: rowHeight,
                transform: `translateY(${String(virtual.start)}px)`,
                paddingLeft: `calc(var(--pad) + ${String(depth * indent)}px)`,
              }}
              className={`absolute top-0 left-0 flex w-full cursor-default items-center gap-1 px-pad ${
                selected ? 'bg-select' : 'hover:bg-hover'
              }`}
              onClick={() => {
                scroller.current?.focus({ preventScroll: true });
                onSelect(entry);
                if (directory) {
                  onToggle(entry.path);
                }
              }}
            >
              <span aria-hidden="true" className="inline-block w-2 shrink-0 text-muted">
                {directory ? (expanded ? '▾' : '▸') : ''}
              </span>
              <span className={`truncate ${directory ? 'font-semibold' : ''}`}>{entry.name}</span>
              {kind !== null && <span className="shrink-0 text-small text-muted">{kind}</span>}
              {loading && <span className="shrink-0 text-small text-muted">…</span>}
            </div>
          );
        })}
      </div>
    </div>
  );
}
