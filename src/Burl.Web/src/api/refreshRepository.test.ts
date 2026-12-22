import { InfiniteQueryObserver, QueryClient, QueryObserver, type InfiniteData } from '@tanstack/react-query';
import { describe, expect, it, vi } from 'vitest';
import type { LogPage } from './history';
import { queryKeys } from './queryKeys';
import { refreshRepository } from './refreshRepository';

const pageSize = 100;

function page(skip: number): LogPage {
  return {
    commits: Array.from({ length: pageSize }, (_, index) => ({
      id: String(skip + index),
      parents: [],
      authorName: 'Alice Example',
      authorEmail: 'alice@example.com',
      authorDate: '2026-03-02T09:00:00+00:00',
      subject: 'Change',
    })),
    hasMore: true,
    suggestCommitGraph: false,
    graph: null,
  };
}

describe('refreshRepository', () => {
  const key = queryKeys.log('r1', {});

  /** A history with five loaded pages whose list shows the first `shown` commits. */
  function setup(shown: number) {
    const client = new QueryClient();
    const requests = vi.fn((skip: number) => Promise.resolve(page(skip)));
    const skips = [0, 1, 2, 3, 4].map((index) => index * pageSize);
    client.setQueryData<InfiniteData<LogPage, number>>(key, { pages: skips.map(page), pageParams: skips });
    const observer = new InfiniteQueryObserver(client, {
      queryKey: key,
      queryFn: ({ pageParam }: { pageParam: number }) => requests(pageParam),
      initialPageParam: 0,
      getNextPageParam: (_: LogPage, all: LogPage[]) => all.length * pageSize,
      staleTime: Infinity,
      meta: { shownCommits: () => shown },
    });
    const pages = () => client.getQueryData<InfiniteData<LogPage, number>>(key)?.pages.length;
    return { client, requests, observer, pages };
  }

  it.each([
    [30, 1],
    [100, 1],
    [101, 2],
    [250, 3],
  ])('with %i commits on screen fetches %i pages again', async (shown, expected) => {
    const { client, requests, observer, pages } = setup(shown);
    const unsubscribe = observer.subscribe(() => undefined);

    await refreshRepository(client, 'r1');

    expect(requests.mock.calls.map(([skip]) => skip)).toEqual(
      Array.from({ length: expected }, (_, index) => index * pageSize),
    );
    expect(pages()).toBe(expected);
    unsubscribe();
  });

  it('keeps one page of a history that is not shown', async () => {
    const { client, requests, pages } = setup(250);

    await refreshRepository(client, 'r1');

    expect(requests).not.toHaveBeenCalled();
    expect(pages()).toBe(1);
  });

  it('fetches a query again that was loading for the first time', async () => {
    const client = new QueryClient();
    const answers: ((value: string) => void)[] = [];
    const observer = new QueryObserver(client, {
      queryKey: queryKeys.status('r1'),
      queryFn: () =>
        new Promise<string>((resolve) => {
          answers.push(resolve);
        }),
    });
    const unsubscribe = observer.subscribe(() => undefined);

    const refreshed = refreshRepository(client, 'r1');
    answers[0]?.('before the change');
    await vi.waitFor(() => {
      expect(answers).toHaveLength(2);
    });
    answers[1]?.('after the change');
    await refreshed;

    expect(observer.getCurrentResult().data).toBe('after the change');
    expect(answers).toHaveLength(2);
    unsubscribe();
  });

  it('leaves the history alone when it is not stale, and other repositories always', async () => {
    const { client, pages } = setup(30);

    await refreshRepository(client, 'r1', (queryKey) => queryKey[2] === 'status');
    await refreshRepository(client, 'r2');

    expect(pages()).toBe(5);
    expect(client.getQueryState(key)?.isInvalidated).toBe(false);
  });
});
