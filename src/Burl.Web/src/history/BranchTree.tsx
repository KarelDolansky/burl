import { useVirtualizer } from '@tanstack/react-virtual';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useMemo, useRef, useState, type KeyboardEvent, type MouseEvent } from 'react';
import { useRemeasure, useRowHeight } from '../ui/rowHeight';
import { fetchFavourites, fetchRefs, fetchTracking, saveFavourites, type GitRef } from '../api/history';
import { queryKeys } from '../api/queryKeys';
import { chordOf } from '../keyboard/chords';
import { useKeymap } from '../keyboard/useCommand';
import { DismissibleError } from '../ui/DismissibleError';
import { ErrorMessage } from '../ui/ErrorMessage';
import { listMoveTarget } from '../ui/listKeys';
import { useCopyText } from '../ui/useCopyText';
import { PaneHeader } from '../ui/PaneHeader';
import { useDebouncedValue } from '../ui/useDebouncedValue';
import { branchTreeRows, initiallyCollapsed, type BranchTreeRow } from './branchTreeRows';
import { TrackingBadge } from './TrackingBadge';
import { visibleText } from '../ui/visibleText';

const indent = 12;
const favouritesKey = ['save-favourites'] as const;

/** The refs the history is limited to: empty means all refs. */
type Selection = readonly string[];

/**
 * Branch tree of the History view (section 5): all refs and HEAD, favourites (★, saved per repository), local
 * branches with ahead/behind against their upstream, remote branches by remote and tags, filtered by a search box.
 * A click limits the history to a ref, `Ctrl+click` adds or removes it; arrow keys move, Enter limits and
 * `Ctrl+Enter` or Space adds or removes. Tab goes to the star of the active ref.
 */
export function BranchTree({
  repoId,
  selection,
  onSelect,
}: {
  repoId: string;
  selection: Selection;
  onSelect: (refs: string[]) => void;
}) {
  const queryClient = useQueryClient();
  const [filter, setFilter] = useState('');
  const [collapsed, setCollapsed] = useState<ReadonlySet<string>>(initiallyCollapsed);
  const [active, setActive] = useState<string | null>(null);
  const scroller = useRef<HTMLDivElement>(null);
  const keymap = useKeymap();
  const clipboard = useCopyText();
  const refs = useQuery({ queryKey: queryKeys.refs(repoId), queryFn: () => fetchRefs(repoId) });
  const favourites = useQuery({
    queryKey: queryKeys.favourites(repoId),
    queryFn: () => fetchFavourites(repoId),
  });
  const save = useMutation({
    mutationKey: favouritesKey,
    scope: { id: `favourites:${repoId}` },
    mutationFn: (names: string[]) => saveFavourites(repoId, names),
    onSettled: () =>
      queryClient.isMutating({ mutationKey: favouritesKey }) === 1
        ? queryClient.invalidateQueries({ queryKey: queryKeys.favourites(repoId) })
        : undefined,
  });

  const rows = useMemo(
    () => branchTreeRows(refs.data ?? [], favourites.data ?? [], filter, collapsed),
    [refs.data, favourites.data, filter, collapsed],
  );
  const rowHeight = useRowHeight();
  const virtualizer = useVirtualizer({
    count: rows.length,
    getScrollElement: () => scroller.current,
    estimateSize: () => rowHeight,
    overscan: 8,
  });
  useRemeasure(virtualizer, rowHeight);
  const virtualItems = virtualizer.getVirtualItems();

  // Ahead/behind only for the local branches on screen (4.10), once scrolling pauses.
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

  const toggleFavourite = (ref: GitRef) => {
    const current = queryClient.getQueryData<string[]>(queryKeys.favourites(repoId)) ?? [];
    const next = current.includes(ref.fullName)
      ? current.filter((name) => name !== ref.fullName)
      : [...current, ref.fullName];
    void queryClient.cancelQueries({ queryKey: queryKeys.favourites(repoId) });
    queryClient.setQueryData(queryKeys.favourites(repoId), next);
    save.mutate(next);
  };

  const choose = (fullName: string, add: boolean) => {
    if (!add) {
      onSelect([fullName]);
      return;
    }
    const next = selection.includes(fullName)
      ? selection.filter((name) => name !== fullName)
      : [...selection.filter((name) => name !== 'HEAD'), fullName];
    onSelect(next);
  };

  const toggleSection = (key: string) => {
    setCollapsed((current) => {
      const next = new Set(current);
      if (!next.delete(key)) {
        next.add(key);
      }
      return next;
    });
  };

  const refRows = rows.filter((row): row is Extract<BranchTreeRow, { kind: 'ref' }> => row.kind === 'ref');
  const onKeyDown = (event: KeyboardEvent) => {
    const index = refRows.findIndex((row) => row.key === active);
    const selected = refRows[index];
    if (selected !== undefined && keymap.isPressed('list.copy', chordOf(event.nativeEvent))) {
      event.preventDefault();
      clipboard.copy(selected.ref.name);
      return;
    }
    const target = listMoveTarget(event, index, refRows.length);
    if (target !== null) {
      event.preventDefault();
      const row = refRows[target];
      if (row !== undefined) {
        setActive(row.key);
        virtualizer.scrollToIndex(rows.indexOf(row), { align: 'auto' });
      }
      return;
    }
    const current = refRows[index];
    if (current !== undefined && (event.key === 'Enter' || event.key === ' ')) {
      event.preventDefault();
      choose(current.ref.fullName, event.key === ' ' || event.ctrlKey || event.metaKey);
      setActive(current.key);
    }
  };

  const special = (name: string, label: string, title: string) => {
    const selected = name === '' ? selection.length === 0 : selection.length === 1 && selection[0] === name;
    return (
      <button
        type="button"
        aria-pressed={selected}
        title={title}
        className={`flex h-row w-full items-center px-pad text-left ${selected ? 'bg-select font-semibold' : 'hover:bg-hover'}`}
        onClick={() => {
          onSelect(name === '' ? [] : [name]);
        }}
      >
        {label}
      </button>
    );
  };

  return (
    <section aria-label="Branches" className="flex min-h-0 flex-1 flex-col">
      <PaneHeader title="Branches" detail={refs.data === undefined ? undefined : String(refs.data.length)} />
      <div className="shrink-0 border-b border-border bg-panel p-1">
        <input
          type="search"
          aria-label="Find a branch or tag"
          placeholder="Find a branch or tag"
          className="h-6 w-full rounded-ui border border-border bg-bg px-1 text-small"
          value={filter}
          onChange={(event) => {
            setFilter(event.target.value);
          }}
        />
      </div>
      <div className="shrink-0 border-b border-border bg-panel">
        {special('', 'All branches and tags', 'Show the history of every branch, remote branch and tag')}
        {special('HEAD', 'HEAD', 'Show the history of the checked-out commit')}
      </div>
      {refs.error !== null && (
        <div className="p-pad">
          <ErrorMessage error={refs.error} />
        </div>
      )}
      {clipboard.failure !== null && (
        <DismissibleError error={clipboard.failure} onDismiss={clipboard.dismiss} />
      )}
      <div
        ref={scroller}
        role="listbox"
        aria-label="Branches and tags"
        aria-multiselectable="true"
        aria-activedescendant={active === null ? undefined : `branch-${active}`}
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
            const style = {
              height: rowHeight,
              transform: `translateY(${String(virtual.start)}px)`,
              paddingLeft: `calc(var(--pad) + ${String(row.depth * indent)}px)`,
            };
            if (row.kind === 'section') {
              return (
                <button
                  key={row.key}
                  type="button"
                  aria-expanded={!row.collapsed}
                  style={style}
                  className="absolute top-0 left-0 flex w-full items-center gap-1 pr-pad text-left text-small font-semibold tracking-[0.04em] text-muted uppercase hover:bg-hover"
                  onClick={() => {
                    toggleSection(row.key);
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
            const selected = selection.includes(row.ref.fullName);
            const state = trackingByBranch.get(row.ref.fullName);
            return (
              <div
                key={row.key}
                id={`branch-${row.key}`}
                role="option"
                aria-label={row.ref.name}
                aria-selected={selected}
                title={visibleText(row.ref.fullName)}
                style={style}
                className={`absolute top-0 left-0 flex w-full cursor-default items-center gap-1 pr-pad ${
                  selected ? 'bg-select' : 'hover:bg-hover'
                } ${row.key === active ? 'outline outline-1 -outline-offset-1 outline-focus' : ''}`}
                onClick={(event: MouseEvent) => {
                  scroller.current?.focus({ preventScroll: true });
                  choose(row.ref.fullName, event.ctrlKey || event.metaKey);
                  setActive(row.key);
                }}
              >
                <button
                  type="button"
                  tabIndex={row.key === active ? 0 : -1}
                  aria-label={`${row.favourite ? 'Remove' : 'Add'} ${row.ref.name} ${row.favourite ? 'from' : 'to'} favourites`}
                  aria-pressed={row.favourite}
                  className={`shrink-0 ${row.favourite ? 'text-lane-1' : 'text-muted opacity-40 hover:opacity-100'}`}
                  onClick={(event) => {
                    event.stopPropagation();
                    scroller.current?.focus({ preventScroll: true });
                    toggleFavourite(row.ref);
                  }}
                >
                  {row.favourite ? '★' : '☆'}
                </button>
                <span className={`min-w-0 flex-1 truncate ${row.ref.isHead ? 'font-semibold' : ''}`}>
                  {visibleText(row.label)}
                </span>
                {state !== undefined && (
                  <TrackingBadge
                    ahead={state.ahead}
                    behind={state.behind}
                    gone={state.gone}
                    upstream={state.upstream}
                  />
                )}
              </div>
            );
          })}
        </div>
      </div>
    </section>
  );
}
