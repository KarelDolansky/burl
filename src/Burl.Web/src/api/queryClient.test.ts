import { onlineManager, QueryObserver, type QueryKey } from '@tanstack/react-query';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { ApiError } from './problem';
import { createQueryClient } from './queryClient';
import { queryKeys } from './queryKeys';
import { setUnreportedChanges } from './unreportedChanges';

describe('createQueryClient', () => {
  beforeEach(() => {
    vi.useFakeTimers();
  });

  afterEach(() => {
    onlineManager.setOnline(true);
    vi.useRealTimers();
  });

  async function ask(queryFn: () => Promise<string>) {
    const observer = new QueryObserver(createQueryClient(), { queryKey: ['q'], queryFn });
    const unsubscribe = observer.subscribe(() => undefined);
    await vi.runAllTimersAsync();
    const result = observer.getCurrentResult();
    unsubscribe();
    return result;
  }

  it.each([404, 409, 500])('does not ask again after the answer %i', async (status) => {
    const queryFn = vi.fn(() => Promise.reject(new ApiError('GET /api/q', status, undefined)));

    expect((await ask(queryFn)).status).toBe('error');
    expect(queryFn).toHaveBeenCalledTimes(1);
  });

  it('asks a few times more without an answer', async () => {
    const queryFn = vi.fn(() => Promise.reject(new TypeError('Failed to fetch')));

    expect((await ask(queryFn)).status).toBe('error');
    expect(queryFn).toHaveBeenCalledTimes(3);
  });

  it('asks the host while the computer is offline', async () => {
    onlineManager.setOnline(false);

    expect((await ask(() => Promise.resolve('data'))).data).toBe('data');
  });

  /** Whether a view that appears a second time asks for its data again. */
  async function asksAgain(queryKey: QueryKey, unreported: boolean): Promise<boolean> {
    const queryClient = createQueryClient();
    setUnreportedChanges(queryClient, 'r1', unreported);
    const queryFn = vi.fn(() => Promise.resolve('data'));
    for (let shown = 0; shown < 2; shown += 1) {
      new QueryObserver(queryClient, { queryKey, queryFn }).subscribe(() => undefined)();
      await vi.advanceTimersByTimeAsync(1000);
    }
    return queryFn.mock.calls.length > 1;
  }

  it('reads what events announce once', async () => {
    expect(await asksAgain(queryKeys.refs('r1'), false)).toBe(false);
    expect(await asksAgain(queryKeys.refs('r1'), true)).toBe(true);
  });

  it('reads again what also changes without an event', async () => {
    expect(await asksAgain(queryKeys.submodules('r1'), false)).toBe(true);
    expect(await asksAgain(queryKeys.settings, false)).toBe(true);
  });
});
