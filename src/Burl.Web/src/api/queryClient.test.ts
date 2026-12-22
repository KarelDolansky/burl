import { onlineManager, QueryObserver } from '@tanstack/react-query';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { ApiError } from './problem';
import { createQueryClient } from './queryClient';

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
});
