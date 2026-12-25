import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, cleanup, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, onTestFinished, vi } from 'vitest';
import { FilterBar } from './FilterBar';
import { readFilters, type HistoryFilters } from './historyUrl';

const repoId = 'a1b2c3d4e5f60718';

describe('FilterBar', () => {
  beforeEach(() => {
    vi.useFakeTimers();
  });

  afterEach(() => {
    cleanup();
    vi.useRealTimers();
  });

  function renderBar() {
    const onChange = vi.fn<(filters: HistoryFilters) => void>();
    const queryClient = new QueryClient();
    const bar = (search: string) => (
      <QueryClientProvider client={queryClient}>
        <FilterBar repoId={repoId} filters={readFilters(new URLSearchParams(search))} onChange={onChange} />
      </QueryClientProvider>
    );
    const view = render(bar(''));
    return {
      onChange,
      show: (search: string) => {
        view.rerender(bar(search));
      },
      type: (text: string) => {
        fireEvent.change(screen.getByRole('searchbox'), { target: { value: text } });
      },
    };
  }

  const pause = () => {
    act(() => {
      vi.advanceTimersByTime(300);
    });
  };

  it('searches once typing pauses', () => {
    const { onChange, type } = renderBar();

    type('fi');
    type('fix');
    pause();

    expect(onChange.mock.calls.map(([filters]) => filters.text)).toEqual(['fix']);
  });

  it('keeps a filter chosen while the typed text waits', () => {
    const address = window.location.href;
    onTestFinished(() => {
      window.history.replaceState(null, '', address);
    });
    const { onChange, show, type } = renderBar();

    type('fix');
    window.history.replaceState(null, '', '?regex=1');
    pause();
    expect(onChange).not.toHaveBeenCalled();

    show('regex=1');
    pause();
    expect(onChange.mock.calls.map(([filters]) => [filters.text, filters.regex])).toEqual([['fix', true]]);
  });
});
