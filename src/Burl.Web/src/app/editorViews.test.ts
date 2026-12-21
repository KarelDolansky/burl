import { afterEach, describe, expect, it, vi } from 'vitest';
import { whenIdle } from './editorViews';

describe('whenIdle', () => {
  afterEach(() => {
    vi.unstubAllGlobals();
    vi.useRealTimers();
  });

  it('runs the callback on an idle callback with the timeout', () => {
    const requestIdleCallback = vi.fn<typeof window.requestIdleCallback>(() => 7);
    const cancelIdleCallback = vi.fn();
    vi.stubGlobal('requestIdleCallback', requestIdleCallback);
    vi.stubGlobal('cancelIdleCallback', cancelIdleCallback);
    const callback = vi.fn();

    const cancel = whenIdle(callback, 2000);
    expect(requestIdleCallback).toHaveBeenCalledWith(callback, { timeout: 2000 });

    cancel();
    expect(cancelIdleCallback).toHaveBeenCalledWith(7);
  });

  it('runs the callback as the next task without idle callbacks', () => {
    vi.useFakeTimers();
    vi.stubGlobal('requestIdleCallback', undefined);
    const callback = vi.fn();

    whenIdle(callback, 2000);
    expect(callback).not.toHaveBeenCalled();
    vi.runAllTimers();

    expect(callback).toHaveBeenCalledOnce();
  });

  it('does not run a cancelled callback', () => {
    vi.useFakeTimers();
    vi.stubGlobal('requestIdleCallback', undefined);
    const callback = vi.fn();

    whenIdle(callback, 2000)();
    vi.runAllTimers();

    expect(callback).not.toHaveBeenCalled();
  });
});
