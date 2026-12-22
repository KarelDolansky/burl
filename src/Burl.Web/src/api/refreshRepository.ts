import type { InfiniteData, QueryClient, QueryKey } from '@tanstack/react-query';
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

/**
 * Marks the queries of a repository stale (those `isStale` picks, or all), so the shown ones are fetched again. A
 * paged history is fetched page by page; pages past the commits on screen are dropped first and load on scrolling.
 * A query that loads for the first time is fetched again afterwards: it may have read the state before the change.
 */
export async function refreshRepository(
  queryClient: QueryClient,
  repoId: string,
  isStale: (queryKey: QueryKey) => boolean = () => true,
): Promise<void> {
  for (const query of queryClient.getQueryCache().findAll({ queryKey: queryKeys.logs(repoId) })) {
    const data = query.state.data as InfiniteData<LogPage, number> | LogPage | undefined;
    if (data === undefined || !('pages' in data) || !isStale(query.queryKey)) {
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
  const filters = { queryKey: queryKeys.repository(repoId) };
  const loading = queryClient.getQueryCache().findAll({
    ...filters,
    fetchStatus: 'fetching',
    predicate: (query) => query.state.data === undefined && isStale(query.queryKey),
  });
  await queryClient.invalidateQueries({ ...filters, predicate: (query) => isStale(query.queryKey) });
  if (loading.length > 0) {
    await queryClient.invalidateQueries({ ...filters, predicate: (query) => loading.includes(query) });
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
