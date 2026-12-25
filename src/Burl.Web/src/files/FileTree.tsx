import { useVirtualizer } from '@tanstack/react-virtual';
import { useRemeasure, useRowHeight } from '../ui/rowHeight';
import { useGitHub } from '../github/useGitHub';
import { useEffect, useRef, useState, type KeyboardEvent } from 'react';
import type { TreeEntry } from '../api/files';
import { useItemActions } from '../app/useItemActions';
import { chordOf } from '../keyboard/chords';
import { useKeymap } from '../keyboard/useCommand';
import { ContextMenu } from '../ui/ContextMenu';
import { DismissibleError } from '../ui/DismissibleError';
import { listMoveTarget } from '../ui/listKeys';
import { useViewList } from '../workspace/viewFocus';
import { parentOf, type TreeRow } from './treeRows';
import { visibleText } from '../ui/visibleText';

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
 * Virtualised file tree of one revision. Up and Down (or J and K), Page Up/Down, Home and End move the selection;
 * Right opens a directory or moves into it, Left closes it or moves to its parent; Enter or a click opens and closes
 * directories. `Ctrl+C` copies the selected path; the context menu also opens the working-tree file or its folder.
 */
export function FileTree({
  repoId,
  rows,
  selectedPath,
  onSelect,
  onToggle,
  commit,
}: {
  repoId: string;
  rows: TreeRow[];
  /** The commit the tree is of; its files open on GitHub from the context menu. */
  commit: string | null;
  selectedPath: string | null;
  /** Selects an entry; files open in the panel. */
  onSelect: (entry: TreeEntry) => void;
  /** Opens or closes a directory. */
  onToggle: (path: string) => void;
}) {
  const scroller = useRef<HTMLDivElement>(null);
  useViewList(scroller);
  const keymap = useKeymap();
  const itemActions = useItemActions(repoId);
  const gitHub = useGitHub(repoId);
  const [menu, setMenu] = useState<{ entry: TreeEntry; x: number; y: number } | null>(null);
  const rowHeight = useRowHeight();
  const virtualizer = useVirtualizer({
    count: rows.length,
    getScrollElement: () => scroller.current,
    estimateSize: () => rowHeight,
    overscan: 12,
  });
  useRemeasure(virtualizer, rowHeight);
  const current = rows.findIndex((row) => row.entry.path === selectedPath);

  useEffect(() => {
    if (current >= 0) {
      virtualizer.scrollToIndex(current, { align: 'auto' });
    }
  }, [current, virtualizer]);

  const pageSize = () => Math.max(1, Math.floor((scroller.current?.clientHeight ?? 0) / rowHeight) - 1);

  const onKeyDown = (event: KeyboardEvent) => {
    const row = rows[current];
    const move = (index: number) => {
      const target = rows[Math.max(0, Math.min(index, rows.length - 1))];
      if (target !== undefined) {
        event.preventDefault();
        onSelect(target.entry);
      }
    };
    if (row !== undefined && keymap.isPressed('list.copy', chordOf(event.nativeEvent))) {
      event.preventDefault();
      itemActions.copy(row.entry.path);
      return;
    }
    if (row !== undefined && (event.key === 'ContextMenu' || (event.key === 'F10' && event.shiftKey))) {
      const element = document.getElementById(`tree-${String(current)}`);
      if (element !== null) {
        event.preventDefault();
        const bounds = element.getBoundingClientRect();
        setMenu({ entry: row.entry, x: bounds.left + 24, y: bounds.bottom });
      }
      return;
    }
    const target = listMoveTarget(event, current, rows.length, pageSize());
    if (target !== null) {
      move(target);
      return;
    }
    switch (event.key) {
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
    <>
      {itemActions.failure !== null && (
        <DismissibleError error={itemActions.failure} onDismiss={itemActions.dismiss} />
      )}
      {gitHub.failure !== null && <DismissibleError error={gitHub.failure} onDismiss={gitHub.dismiss} />}
      <div
        ref={scroller}
        role="tree"
        aria-label="Files"
        data-view-list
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
                onContextMenu={(event) => {
                  event.preventDefault();
                  scroller.current?.focus({ preventScroll: true });
                  if (!directory) {
                    onSelect(entry);
                  }
                  setMenu({ entry, x: event.clientX, y: event.clientY });
                }}
              >
                <span aria-hidden="true" className="inline-block w-2 shrink-0 text-muted">
                  {directory ? (expanded ? '▾' : '▸') : ''}
                </span>
                <span className={`truncate ${directory ? 'font-semibold' : ''}`}>
                  {visibleText(entry.name)}
                </span>
                {kind !== null && <span className="shrink-0 text-small text-muted">{kind}</span>}
                {loading && <span className="shrink-0 text-small text-muted">…</span>}
              </div>
            );
          })}
        </div>
      </div>
      {menu !== null && (
        <ContextMenu
          x={menu.x}
          y={menu.y}
          label={menu.entry.path}
          actions={[
            ...itemActions.pathActions(menu.entry.path, menu.entry.kind === 'Directory'),
            ...(commit === null || menu.entry.kind === 'Directory'
              ? []
              : gitHub.fileActions(commit, menu.entry.path)),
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
