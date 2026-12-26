import { act, renderHook } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import type { ChangeItem } from './changeGroups';
import { useLeaving } from './useLeaving';

const change = (group: 'staged' | 'unstaged', path: string): ChangeItem => ({
  key: `${group}:${path}`,
  group,
  path,
  type: 'Modified',
  originalPath: null,
  isDirectory: false,
});
const a = change('unstaged', 'a');
const b = change('unstaged', 'b');

describe('useLeaving', () => {
  function renderLeaving() {
    const view = renderHook(({ items, busy }) => useLeaving(items, busy), {
      initialProps: { items: [a, b], busy: true },
    });
    act(() => {
      view.result.current.add([a]);
      view.result.current.add([b]);
    });
    return view;
  }

  it('keeps the changes while they are still shown', () => {
    const { result } = renderLeaving();

    expect(result.current.leaving).toEqual([a, b]);
  });

  it('forgets a change that left, so that it can be staged when it comes back', () => {
    const { result, rerender } = renderLeaving();

    rerender({ items: [change('staged', 'a'), b], busy: true });
    expect(result.current.leaving).toEqual([b]);

    rerender({ items: [a, b], busy: true });
    expect(result.current.leaving).toEqual([b]);
  });

  it('forgets all of them when nothing runs any more, as after a write that failed', () => {
    const { result, rerender } = renderLeaving();

    rerender({ items: [a, b], busy: false });

    expect(result.current.leaving).toEqual([]);
  });
});
