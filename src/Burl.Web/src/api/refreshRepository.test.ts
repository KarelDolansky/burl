import { InfiniteQueryObserver, QueryClient, QueryObserver, type InfiniteData } from '@tanstack/react-query';
import { describe, expect, it, vi } from 'vitest';
import type { LogPage } from './history';
import { queryKeys } from './queryKeys';
import { trackReads } from './reads';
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

  /** A shown status whose fetches are answered by hand; `signals` belong to the fetches started so far. */
  function shownStatus() {
    const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const answers: ((value: string) => void)[] = [];
    const signals: AbortSignal[] = [];
    client.setQueryData(queryKeys.status('r1'), 'at first');
    const observer = new QueryObserver(client, {
      queryKey: queryKeys.status('r1'),
      queryFn: ({ signal }) =>
        new Promise<string>((resolve, reject) => {
          answers.push(resolve);
          signals.push(signal);
          signal.addEventListener('abort', () => {
            reject(new Error('aborted'));
          });
        }),
      staleTime: Infinity,
    });
    const unsubscribe = observer.subscribe(() => undefined);
    const fetches = async (count: number) => {
      await vi.waitFor(() => {
        expect(answers).toHaveLength(count);
      });
    };
    return { client, answers, signals, fetches, unsubscribe, data: () => observer.getCurrentResult().data };
  }

  it('cancels a running fetch and starts a new one', async () => {
    const { client, answers, signals, unsubscribe, data } = shownStatus();
    void refreshRepository(client, 'r1');

    const refreshed = refreshRepository(client, 'r1');

    expect(signals.map((signal) => signal.aborted)).toEqual([true, false]);
    answers[1]?.('after the change');
    await refreshed;
    expect(data()).toBe('after the change');
    unsubscribe();
  });

  it('lets a running fetch finish and fetches once more for all changes meanwhile', async () => {
    const { client, answers, signals, fetches, unsubscribe, data } = shownStatus();
    const change = () => refreshRepository(client, 'r1', { running: 'finish' });
    const changes = [change(), change(), change(), change()];
    expect(answers).toHaveLength(1);

    answers[0]?.('first');
    await fetches(2);
    expect(data()).toBe('first');
    changes.push(change());
    answers[1]?.('second');
    await fetches(3);
    expect(data()).toBe('second');
    answers[2]?.('third');
    await Promise.all(changes);

    expect(data()).toBe('third');
    expect(answers).toHaveLength(3);
    expect(signals.some((signal) => signal.aborted)).toBe(false);
    unsubscribe();
  });

  it('fetches again when the running fetch is cancelled', async () => {
    const { client, answers, fetches, unsubscribe, data } = shownStatus();
    const failing = refreshRepository(client, 'r1', { running: 'finish' });
    const refreshed = refreshRepository(client, 'r1', { running: 'finish' });

    void client.cancelQueries({ queryKey: queryKeys.status('r1') });
    await fetches(2);
    answers[1]?.('after the change');
    await Promise.all([failing, refreshed]);

    expect(data()).toBe('after the change');
    unsubscribe();
  });

  describe('with a change that happened before', () => {
    /** Runs `act` and returns a moment after it, which no later read can share. */
    async function momentAfter(act: () => unknown): Promise<number> {
      act();
      const moment = performance.now();
      await new Promise((resolve) => setTimeout(resolve, 2));
      return moment;
    }

    it('keeps an answer that was asked for afterwards', async () => {
      const { client, answers, unsubscribe, data } = shownStatus();
      trackReads(client);
      const change = await momentAfter(() => undefined);
      const read = refreshRepository(client, 'r1');
      answers[0]?.('after the change');
      await read;

      await refreshRepository(client, 'r1', { changedAt: change, running: 'finish' });

      expect(answers).toHaveLength(1);
      expect(data()).toBe('after the change');
      expect(client.getQueryState(queryKeys.status('r1'))?.isInvalidated).toBe(false);
      unsubscribe();
    });

    it('lets a fetch finish that was started afterwards, and fetches once more when it brings nothing', async () => {
      const { client, answers, fetches, unsubscribe, data } = shownStatus();
      trackReads(client);
      const change = await momentAfter(() => undefined);
      void refreshRepository(client, 'r1');
      const first = refreshRepository(client, 'r1', { changedAt: change, running: 'finish' });
      answers[0]?.('after the change');
      await first;
      expect(answers).toHaveLength(1);

      const next = await momentAfter(() => undefined);
      void refreshRepository(client, 'r1');
      const second = refreshRepository(client, 'r1', { changedAt: next, running: 'finish' });
      void client.cancelQueries({ queryKey: queryKeys.status('r1') });
      await fetches(3);
      answers[2]?.('after the next change');
      await second;

      expect(data()).toBe('after the next change');
      unsubscribe();
    });

    it('fetches again what was asked for before', async () => {
      const { client, answers, fetches, unsubscribe, data } = shownStatus();
      trackReads(client);
      const change = await momentAfter(() => refreshRepository(client, 'r1'));

      const refreshed = refreshRepository(client, 'r1', { changedAt: change, running: 'finish' });
      answers[0]?.('before the change');
      await fetches(2);
      answers[1]?.('after the change');
      await refreshed;

      expect(data()).toBe('after the change');
      unsubscribe();
    });

    it('counts a history from its oldest page', async () => {
      const { client, requests, observer } = setup(250);
      trackReads(client);
      const unsubscribe = observer.subscribe(() => undefined);
      const change = await momentAfter(() => undefined);
      await observer.fetchNextPage();
      requests.mockClear();

      await refreshRepository(client, 'r1', { changedAt: change, running: 'finish' });

      expect(requests.mock.calls.map(([skip]) => skip)).toEqual([0, 100, 200]);
      unsubscribe();
    });

    it('marks a query stale that loads for a view already gone', async () => {
      const { client, answers, unsubscribe } = shownStatus();
      unsubscribe();
      trackReads(client);
      const key = queryKeys.refs('r1');
      new QueryObserver(client, {
        queryKey: key,
        queryFn: () => new Promise<string>((resolve) => answers.push(resolve)),
      }).subscribe(() => undefined)();
      const change = await momentAfter(() => undefined);

      const refreshed = refreshRepository(client, 'r1', { changedAt: change, running: 'finish' });
      answers[0]?.('before the change');
      await refreshed;

      expect(client.getQueryState(key)?.isInvalidated).toBe(true);
    });
  });

  it('drops the hidden pages of a history once its running fetch has ended', async () => {
    const { client, requests, observer, pages } = setup(30);
    const unsubscribe = observer.subscribe(() => undefined);
    const next = observer.fetchNextPage();

    await Promise.all([refreshRepository(client, 'r1', { running: 'finish' }), next]);

    expect(requests.mock.calls.map(([skip]) => skip)).toEqual([500, 0]);
    expect(pages()).toBe(1);
    unsubscribe();
  });

  it('leaves the history alone when it is not stale, and other repositories always', async () => {
    const { client, pages } = setup(30);

    await refreshRepository(client, 'r1', { isStale: (queryKey) => queryKey[2] === 'status' });
    await refreshRepository(client, 'r2');

    expect(pages()).toBe(5);
    expect(client.getQueryState(key)?.isInvalidated).toBe(false);
  });
});
