import { act, renderHook } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, onTestFinished, vi } from 'vitest';
import { pauseMs, useSelectionAhead } from './useSelectionAhead';

const repeatMs = 33;

describe('useSelectionAhead', () => {
  beforeEach(() => {
    vi.useFakeTimers();
  });

  afterEach(() => {
    vi.useRealTimers();
  });

  /** A list whose details follow `show`, as they follow the address. */
  function renderSelection() {
    const show = vi.fn<(target: string) => void>();
    const view = renderHook(({ shown }) => useSelectionAhead(shown, show), { initialProps: { shown: 'a' } });
    show.mockImplementation((target) => {
      view.rerender({ shown: target });
    });
    const move = (target: string, after = 0) => {
      act(() => {
        vi.advanceTimersByTime(after);
      });
      act(() => {
        view.result.current.move(target);
      });
    };
    const shown = () => show.mock.calls.map(([target]) => target);
    return { view, move, shown };
  }

  it('shows single moves at once', () => {
    const { view, move, shown } = renderSelection();

    move('b');
    move('c', pauseMs);

    expect(shown()).toEqual(['b', 'c']);
    expect(view.result.current.ahead).toBeNull();
  });

  it('shows only the first and the last move of a held key', () => {
    const { view, move, shown } = renderSelection();

    for (const target of ['b', 'c', 'd', 'e']) {
      move(target, repeatMs);
    }
    expect(shown()).toEqual(['b']);
    expect(view.result.current.ahead).toBe('e');

    act(() => {
      vi.advanceTimersByTime(pauseMs);
    });
    expect(shown()).toEqual(['b', 'e']);
    expect(view.result.current.ahead).toBeNull();
  });

  it('gives a pending move up when something else is shown', () => {
    const { view, move, shown } = renderSelection();
    move('b');
    move('c', repeatMs);

    view.rerender({ shown: 'elsewhere' });
    expect(view.result.current.ahead).toBeNull();
    act(() => {
      vi.advanceTimersByTime(pauseMs);
    });

    expect(shown()).toEqual(['b']);
  });

  it('gives a pending move up when the address has changed and the page has not followed yet', () => {
    const address = window.location.href;
    onTestFinished(() => {
      window.history.replaceState(null, '', address);
    });
    const { view, move, shown } = renderSelection();
    move('b');
    move('c', repeatMs);

    window.history.replaceState(null, '', '/elsewhere');
    act(() => {
      vi.advanceTimersByTime(pauseMs);
    });

    expect(shown()).toEqual(['b']);
    expect(view.result.current.ahead).toBeNull();
  });

  it('shows nothing after the list is gone', () => {
    const { view, move, shown } = renderSelection();
    move('b');
    move('c', repeatMs);

    view.unmount();
    vi.advanceTimersByTime(pauseMs);

    expect(shown()).toEqual(['b']);
  });
});
