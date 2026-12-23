import type { InfiniteData, Query, QueryClient, QueryKey } from '@tanstack/react-query';
import type { LogPage } from './history';
import { queryKeys } from './queryKeys';

declare module '@tanstack/react-query' {
  interface Register {
    queryMeta: {
      /** Of a paged history: how many of its commits must stay loaded, because the list shows them. */
      shownCommits?: () => number;
    };
  }
}

/** Queries that are fetched again once their running fetch has ended. */
const waiting = new WeakMap<Query, Promise<void>>();

/**
 * Marks the queries of a repository stale (those `isStale` picks, or all), so the shown ones are fetched again. A
 * paged history is fetched page by page; pages past the commits on screen are dropped first and load on scrolling.
 *
 * A running fetch may have read the state before the change. `restart` cancels it, which ends its git process; a
 * query that loads for the first time cannot be restarted and is fetched again afterwards. `finish` is for changes
 * that come one after another: every running fetch ends first, and all changes meanwhile cause one more. Restarting
 * would never show anything while the changes come faster than git answers.
 */
export async function refreshRepository(
  queryClient: QueryClient,
  repoId: string,
  isStale: (queryKey: QueryKey) => boolean = () => true,
  running: 'restart' | 'finish' = 'restart',
): Promise<void> {
  const stale = queryClient.getQueryCache().findAll({
    queryKey: queryKeys.repository(repoId),
    predicate: (query) => isStale(query.queryKey),
  });
  const finishing = new Set(
    stale.filter(
      (query) =>
        query.state.fetchStatus === 'fetching' && (running === 'finish' || query.state.data === undefined),
    ),
  );
  const others = new Set(stale.filter((query) => !finishing.has(query)));
  dropHiddenPages(queryClient, repoId, others);
  await Promise.all([
    queryClient.invalidateQueries({ predicate: (query) => others.has(query) }),
    ...[...finishing].map((query) => fetchAgain(queryClient, repoId, query)),
  ]);
}

/** Fetches a query once more after its running fetch, however often it is asked for meanwhile. */
function fetchAgain(queryClient: QueryClient, repoId: string, query: Query): Promise<void> {
  const only = { predicate: (candidate: Query) => candidate === query };
  const again =
    waiting.get(query) ??
    queryClient.refetchQueries(only, { cancelRefetch: false }).then(() => {
      waiting.delete(query);
      dropHiddenPages(queryClient, repoId, new Set([query]));
      return queryClient.invalidateQueries(only);
    });
  waiting.set(query, again);
  return again;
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
