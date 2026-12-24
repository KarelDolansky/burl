import type { InfiniteData, Query, QueryClient, QueryKey } from '@tanstack/react-query';
import type { LogPage } from './history';
import { queryKeys } from './queryKeys';
import { answeredAfter, noteRestart } from './reads';

declare module '@tanstack/react-query' {
  interface Register {
    queryMeta: {
      /** Of a paged history: how many of its commits must stay loaded, because the list shows them. */
      shownCommits?: () => number;
    };
  }
}

/** Queries whose running fetch ends first, with the moment of the last change it may have missed. */
const waiting = new WeakMap<Query, { ended: Promise<void>; changedAt: number }>();

interface RefreshOptions {
  /** The queries that may have changed; all by default. */
  isStale?: (queryKey: QueryKey) => boolean;
  /**
   * `restart` cancels a running fetch, which ends its git process; a query that loads for the first time cannot be
   * restarted. `finish` is for changes that come one after another: every running fetch ends first, and all changes
   * meanwhile cause one more. Restarting would never show anything while the changes come faster than git answers.
   */
  running?: 'restart' | 'finish';
  /** When the last change happened (`performance.now()`); answers asked for later have seen it and stay. Now by default. */
  changedAt?: number;
}

/**
 * Marks the queries of a repository stale, so the shown ones are fetched again. A paged history is fetched page by
 * page; pages past the commits on screen are dropped first and load on scrolling.
 */
export async function refreshRepository(
  queryClient: QueryClient,
  repoId: string,
  { isStale = () => true, running = 'restart', changedAt = performance.now() }: RefreshOptions = {},
): Promise<void> {
  const stale = queryClient.getQueryCache().findAll({
    queryKey: queryKeys.repository(repoId),
    predicate: (query) => isStale(query.queryKey),
  });
  const fetching = stale.filter((query) => query.state.fetchStatus === 'fetching');
  const finishing = new Set(
    fetching.filter((query) => running === 'finish' || query.state.data === undefined || !query.isActive()),
  );
  const others = new Set(stale.filter((query) => !finishing.has(query) && !answeredAfter(query, changedAt)));
  fetching.filter((query) => others.has(query)).forEach(noteRestart);
  dropHiddenPages(queryClient, repoId, others);
  await Promise.all([
    queryClient.invalidateQueries({ predicate: (query) => others.has(query) }),
    ...[...finishing].map((query) => fetchAgain(queryClient, repoId, query, changedAt)),
  ]);
}

/** Fetches a query once more after its running fetch, unless that one was started after the change. */
function fetchAgain(
  queryClient: QueryClient,
  repoId: string,
  query: Query,
  changedAt: number,
): Promise<void> {
  const already = waiting.get(query);
  if (already !== undefined) {
    already.changedAt = Math.max(already.changedAt, changedAt);
    return already.ended;
  }
  const only = { predicate: (candidate: Query) => candidate === query };
  const change = { ended: Promise.resolve(), changedAt };
  const running = query.fetch(undefined, { cancelRefetch: false }).catch(() => undefined);
  change.ended = running.then(() => {
    waiting.delete(query);
    if (answeredAfter(query, change.changedAt)) {
      return;
    }
    dropHiddenPages(queryClient, repoId, new Set([query]));
    return queryClient.invalidateQueries(only);
  });
  waiting.set(query, change);
  return change.ended;
}

/** Drops the pages past the commits on screen of the histories among `queries`. */
function dropHiddenPages(queryClient: QueryClient, repoId: string, queries: ReadonlySet<Query>): void {
  const histories = queryClient.getQueryCache().findAll({
    queryKey: queryKeys.logs(repoId),
    predicate: (query) => queries.has(query),
  });
  for (const query of histories) {
    const data = query.state.data as InfiniteData<LogPage, number> | LogPage | undefined;
    if (data === undefined || !('pages' in data)) {
      continue;
    }
    const shown = query.isActive() ? (query.meta?.shownCommits?.() ?? 0) : 0;
    const kept = pagesHolding(data.pages, shown);
    if (kept < data.pages.length) {
      queryClient.setQueryData<InfiniteData<LogPage, number>>(
        query.queryKey,
        { pages: data.pages.slice(0, kept), pageParams: data.pageParams.slice(0, kept) },
        { updatedAt: query.state.dataUpdatedAt },
      );
    }
  }
}

/** How many pages hold the first `commits` commits; at least one. */
function pagesHolding(pages: readonly LogPage[], commits: number): number {
  let count = 1;
  let held = pages[0]?.commits.length ?? 0;
  while (count < pages.length && held < commits) {
    held += pages[count]?.commits.length ?? 0;
    count += 1;
  }
  return count;
}
