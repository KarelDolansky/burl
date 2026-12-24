import { act, renderHook } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { useNow } from './useNow';

const start = new Date(2026, 11, 17, 12, 0, 0);

describe('useNow', () => {
  beforeEach(() => {
    vi.useFakeTimers({ now: start });
  });

  afterEach(() => {
    vi.restoreAllMocks();
    vi.useRealTimers();
  });

  it('moves on every minute', () => {
    const { result } = renderHook(() => useNow());
    expect(result.current).toEqual(start);

    act(() => {
      vi.advanceTimersByTime(60_000);
    });

    expect(result.current).toEqual(new Date(start.getTime() + 60_000));
  });

  it('stands still while the window is hidden and catches up when it is shown', () => {
    const visibility = vi.spyOn(document, 'visibilityState', 'get').mockReturnValue('hidden');
    const { result } = renderHook(() => useNow());
    act(() => {
      vi.advanceTimersByTime(3_600_000);
    });
    expect(result.current).toEqual(start);

    act(() => {
      visibility.mockReturnValue('visible');
      document.dispatchEvent(new Event('visibilitychange'));
    });

    expect(result.current).toEqual(new Date(start.getTime() + 3_600_000));
  });
});
