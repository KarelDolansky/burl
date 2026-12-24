import { useInfiniteQuery } from '@tanstack/react-query';
import { useCallback, useMemo, useRef } from 'react';
import { fetchLog, type CommitSummary, type LogQuery } from '../api/history';
import { queryKeys } from '../api/queryKeys';
import { maxDrawnLanes, type GraphRow } from './graphGeometry';

/**
 * The pages of history loaded so far, joined: commits, their graph rows (null without a graph) and paging state. A
 * refresh keeps the pages down to the last commit reported to `onShown`.
 */
export function useHistory(repoId: string, query: LogQuery) {
  const shown = useRef(0);
  const shownCommits = useCallback(() => shown.current, []);
  const onShown = useCallback((commits: number) => {
    shown.current = commits;
  }, []);
  const pages = useInfiniteQuery({
    queryKey: queryKeys.log(repoId, query),
    queryFn: ({ pageParam, signal }) =>
      fetchLog(repoId, { ...query, lanes: maxDrawnLanes, skip: pageParam }, signal),
    initialPageParam: 0,
    meta: { shownCommits },
    getNextPageParam: (last, all) =>
      last.hasMore ? all.reduce((count, page) => count + page.commits.length, 0) : undefined,
  });
  const loaded = pages.data?.pages;
  const commits = useMemo<CommitSummary[]>(() => loaded?.flatMap((page) => page.commits) ?? [], [loaded]);
  const graph = useMemo<GraphRow[] | null>(() => {
    if (loaded === undefined || loaded.some((page) => page.graph === null || page.graph === undefined)) {
      return null;
    }
    return loaded.flatMap((page) => page.graph ?? []);
  }, [loaded]);
  return {
    commits,
    graph,
    suggestCommitGraph: loaded?.[0]?.suggestCommitGraph ?? false,
    loaded: loaded !== undefined,
    error: pages.error,
    hasMore: pages.hasNextPage,
    loadingMore: pages.isFetchingNextPage,
    loadMore: pages.fetchNextPage,
    onShown,
  };
}
