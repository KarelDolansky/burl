import { useVirtualizer } from '@tanstack/react-virtual';
import { useImperativeHandle, useMemo, useRef, type KeyboardEvent, type Ref } from 'react';
import { useRemeasure, useRowHeight } from '../ui/rowHeight';
import { chordOf } from '../keyboard/chords';
import { useKeymap } from '../keyboard/useCommand';
import { listMoveTarget } from '../ui/listKeys';
import { useViewList } from '../workspace/viewFocus';
import { ChangeBadge } from './ChangeBadge';
import type { ChangeGroup, ChangeItem } from './changeGroups';
import { visibleItems, type ChangeRow } from './changeRows';
import { visibleText } from '../ui/visibleText';

export interface ChangeListHandle {
  focus: () => void;
}

const indent = 12;
const noPaths: ReadonlySet<string> = new Set();

/** A button on a row or a group label that changes the working tree or the index. */
export interface ListAction {
  label: string;
  /** Short text on the button; the label is its accessible name. */
  text: string;
  onSelect: () => void;
}

export interface LineCounts {
  additions: number;
  deletions: number;
}

/**
 * Grouped, virtualised list of changed paths, flat or as a directory tree. Arrow keys, J/K, Page Up/Down, Home and
 * End move the selection through the paths shown. Where several paths can be selected, Shift with a click or one of
 * these keys selects a range and Ctrl+click adds or removes a path. The context menu key, Shift+F10 or a right click asks for the selected
 * path's context menu. Where the list can change the repository, Space stages or unstages the selected path, Delete
 * asks to discard its changes, and rows and group labels carry buttons for the same.
 */
export function ChangeList({
  ref,
  label = 'Changed files',
  viewList = false,
  rows,
  selectedKey,
  selectedKeys,
  expanded = noPaths,
  dirtyPaths = noPaths,
  counts,
  onSelect,
  onExtendSelection,
  onToggleSelection,
  onOpen,
  onToggleDirectory,
  onToggleUntracked,
  onContextMenu,
  onCopy,
  onToggleStage,
  onDiscard,
  rowAction,
  groupAction,
}: {
  ref?: Ref<ChangeListHandle>;
  /** Accessible name of the list. */
  label?: string;
  /** It is the main list of its view, which gets the focus when a shortcut opens the view. */
  viewList?: boolean;
  rows: ChangeRow[];
  selectedKey: string | null;
  /** All selected items where several can be selected; `selectedKey` is the active one of them. */
  selectedKeys?: ReadonlySet<string>;
  /** Untracked directories whose files are listed. */
  expanded?: ReadonlySet<string>;
  /** Working-tree files with unsaved edits. */
  dirtyPaths?: ReadonlySet<string>;
  /** Added and deleted lines by item key; binary files have no counts. */
  counts?: ReadonlyMap<string, LineCounts>;
  onSelect: (item: ChangeItem) => void;
  /** Selects the range up to the item (Shift+click, Shift+arrows). */
  onExtendSelection?: (item: ChangeItem) => void;
  /** Adds the item to the selection or removes it (Ctrl+click). */
  onToggleSelection?: (item: ChangeItem) => void;
  /** Opens the item (Enter, double click or `Ctrl+D`). */
  onOpen?: (item: ChangeItem) => void;
  /** Collapses or expands a directory of the tree, by row key. */
  onToggleDirectory: (key: string) => void;
  /** Lists the files of an untracked directory or hides them, by its path (a click, Enter, Right and Left). */
  onToggleUntracked?: (path: string) => void;
  /** Opens the context menu of a path at a viewport position. */
  onContextMenu?: (item: ChangeItem, position: { x: number; y: number }) => void;
  /** Copies the selected path (`Ctrl+C`). */
  onCopy?: (item: ChangeItem) => void;
  /** Stages or unstages the selected path (`Space`). */
  onToggleStage?: (item: ChangeItem) => void;
  /** Asks to discard the changes of the selected path (`Delete`). */
  onDiscard?: (item: ChangeItem) => void;
  /** The button shown on a row while it is selected or hovered. */
  rowAction?: (item: ChangeItem) => ListAction | null;
  /** The button shown on a group label. */
  groupAction?: (group: ChangeGroup) => ListAction | null;
}) {
  const items = useMemo(() => visibleItems(rows), [rows]);
  const scroller = useRef<HTMLDivElement>(null);
  useViewList(scroller, viewList);
  useImperativeHandle(ref, () => ({
    focus: () => {
      scroller.current?.focus({ preventScroll: true });
    },
  }));
  const keymap = useKeymap();
  const rowHeight = useRowHeight();
  const virtualizer = useVirtualizer({
    count: rows.length,
    getScrollElement: () => scroller.current,
    estimateSize: () => rowHeight,
    overscan: 12,
  });
  useRemeasure(virtualizer, rowHeight);

  const pageSize = () => Math.max(1, Math.floor((scroller.current?.clientHeight ?? 0) / rowHeight) - 1);

  const move = (target: ChangeItem | undefined, extend: boolean) => {
    if (target === undefined) {
      return;
    }
    if (extend && onExtendSelection !== undefined) {
      onExtendSelection(target);
    } else {
      onSelect(target);
    }
    const rowIndex = rows.findIndex((row) => row.kind === 'item' && row.item.key === target.key);
    virtualizer.scrollToIndex(rowIndex, { align: 'auto' });
  };

  const onKeyDown = (event: KeyboardEvent) => {
    const current = items.findIndex((item) => item.key === selectedKey);
    const chord = chordOf(event.nativeEvent);
    if (onCopy !== undefined && keymap.isPressed('list.copy', chord)) {
      const item = items[current];
      if (item !== undefined) {
        event.preventDefault();
        onCopy(item);
      }
      return;
    }
    if (onToggleStage !== undefined && keymap.isPressed('changes.toggleStage', chord)) {
      const item = items[current];
      if (item !== undefined) {
        event.preventDefault();
        onToggleStage(item);
      }
      return;
    }
    if (onDiscard !== undefined && keymap.isPressed('changes.discard', chord)) {
      const item = items[current];
      if (item !== undefined) {
        event.preventDefault();
        onDiscard(item);
      }
      return;
    }
    if (onOpen !== undefined && (chord === 'Enter' || keymap.isPressed('fileList.openDiff', chord))) {
      const item = items[current];
      if (item !== undefined) {
        event.preventDefault();
        onOpen(item);
      }
      return;
    }
    if (event.key === 'ContextMenu' || (event.key === 'F10' && event.shiftKey)) {
      const item = items[current];
      const row = item === undefined ? null : document.getElementById(`change-${item.key}`);
      if (item !== undefined && row !== null && onContextMenu !== undefined) {
        event.preventDefault();
        const bounds = row.getBoundingClientRect();
        onContextMenu(item, { x: bounds.left + 24, y: bounds.bottom });
      }
      return;
    }
    if (chord === 'Right' || chord === 'Left' || chord === 'Enter') {
      const item = items[current];
      if (item?.isDirectory === true) {
        event.preventDefault();
        const open = expanded.has(item.path);
        if (chord === 'Right' && open) {
          move(items[current + 1], false);
        } else if (chord !== 'Left' || open) {
          onToggleUntracked?.(item.path);
        }
      } else if (chord === 'Left' && item?.parent !== undefined) {
        event.preventDefault();
        move(
          items.find((candidate) => candidate.path === item.parent),
          false,
        );
      }
      return;
    }
    const target = listMoveTarget(event, current, items.length, pageSize());
    if (target !== null) {
      event.preventDefault();
      move(items[target], event.shiftKey);
    }
  };

  return (
    <div
      ref={scroller}
      role="listbox"
      aria-label={label}
      data-view-list={viewList ? '' : undefined}
      aria-multiselectable={onExtendSelection === undefined ? undefined : true}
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
            const action = groupAction?.(row.group) ?? null;
            return (
              <div
                key={`group-${row.group.id}`}
                role="presentation"
                style={style}
                className="absolute top-0 left-0 flex w-full items-center gap-2 border-y border-border bg-panel-2 px-pad font-semibold text-text"
              >
                <span className="flex items-center gap-2">
                  {row.group.label}
                  <span className="rounded-full bg-select px-1.5 text-small leading-4 font-semibold">
                    {row.group.items.length}
                  </span>
                </span>
                {action !== null && (
                  <button
                    type="button"
                    tabIndex={-1}
                    title={action.label}
                    aria-label={action.label}
                    className="ml-auto rounded-ui px-1 text-small font-normal text-muted hover:bg-hover hover:text-text"
                    onClick={action.onSelect}
                  >
                    {action.text}
                  </button>
                )}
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
                  title={visibleText(row.path)}
                  className="flex h-full min-w-0 flex-1 items-center gap-1 px-pad text-left hover:bg-hover"
                  style={{ paddingLeft: `calc(var(--pad) + ${String(row.depth * indent)}px)` }}
                  onClick={() => {
                    onToggleDirectory(row.key);
                  }}
                >
                  <span aria-hidden="true" className="inline-block w-2 shrink-0 text-muted">
                    {row.collapsed ? '▸' : '▾'}
                  </span>
                  <span className="truncate">{visibleText(row.name)}</span>
                  <span className="font-mono text-small text-muted">{row.count}</span>
                </button>
              </div>
            );
          }
          const { item, name, detail, depth } = row;
          const selected = selectedKeys?.has(item.key) ?? item.key === selectedKey;
          const itemCounts = counts?.get(item.key);
          const action = rowAction?.(item) ?? null;
          return (
            <div
              key={item.key}
              role="presentation"
              style={style}
              className={`group absolute top-0 left-0 flex w-full items-center ${
                selected ? 'bg-select' : 'hover:bg-hover'
              } ${item.key === selectedKey && (selectedKeys?.size ?? 1) > 1 ? 'shadow-[inset_2px_0_0_var(--accent)]' : ''}`}
            >
              <div
                id={`change-${item.key}`}
                role="option"
                aria-selected={selected}
                aria-expanded={item.isDirectory ? expanded.has(item.path) : undefined}
                title={visibleText(
                  item.originalPath === null ? item.path : `${item.originalPath} → ${item.path}`,
                )}
                style={{ paddingLeft: `calc(var(--pad) + ${String(depth * indent)}px)` }}
                className="flex h-full min-w-0 flex-1 cursor-default items-center gap-2 px-pad"
                onMouseDown={(event) => {
                  if (event.shiftKey) {
                    // No text selection up to the clicked row.
                    event.preventDefault();
                  }
                }}
                onClick={(event) => {
                  scroller.current?.focus({ preventScroll: true });
                  if (event.shiftKey && onExtendSelection !== undefined) {
                    onExtendSelection(item);
                  } else if ((event.ctrlKey || event.metaKey) && onToggleSelection !== undefined) {
                    onToggleSelection(item);
                  } else {
                    onSelect(item);
                    if (item.isDirectory) {
                      onToggleUntracked?.(item.path);
                    }
                  }
                }}
                onDoubleClick={
                  onOpen === undefined
                    ? undefined
                    : () => {
                        onOpen(item);
                      }
                }
                onContextMenu={
                  onContextMenu === undefined
                    ? undefined
                    : (event) => {
                        event.preventDefault();
                        scroller.current?.focus({ preventScroll: true });
                        if (!selected) {
                          onSelect(item);
                        }
                        onContextMenu(item, { x: event.clientX, y: event.clientY });
                      }
                }
              >
                <ChangeBadge type={item.type} />
                <span className="min-w-0 truncate">
                  {item.isDirectory && (
                    <span aria-hidden="true" className="mr-1 inline-block w-2 text-muted">
                      {expanded.has(item.path) ? '▾' : '▸'}
                    </span>
                  )}
                  {visibleText(name)}
                  {item.isDirectory ? '/' : ''}
                </span>
                {item.group !== 'staged' && dirtyPaths.has(item.path) && (
                  <span aria-label="unsaved changes" title="Unsaved changes" className="-ml-1 text-accent">
                    ●
                  </span>
                )}
                <span className="min-w-0 flex-1 truncate text-muted">{visibleText(detail)}</span>
                {itemCounts !== undefined && (
                  <span className="shrink-0 font-mono text-small">
                    {itemCounts.additions > 0 && (
                      <span className="text-status-ok">+{itemCounts.additions}</span>
                    )}
                    {itemCounts.deletions > 0 && (
                      <span className="ml-1 text-status-fail">−{itemCounts.deletions}</span>
                    )}
                  </span>
                )}
              </div>
              {action !== null && (
                <button
                  type="button"
                  tabIndex={-1}
                  title={action.label}
                  aria-label={action.label}
                  className={`mr-pad h-4 w-4 shrink-0 rounded-ui font-mono leading-none hover:bg-hover ${
                    selected ? '' : 'invisible group-hover:visible'
                  }`}
                  onClick={(event) => {
                    event.stopPropagation();
                    action.onSelect();
                  }}
                >
                  {action.text}
                </button>
              )}
            </div>
          );
        })}
      </div>
    </div>
  );
}
