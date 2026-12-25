import { act, renderHook } from '@testing-library/react';
import type { KeyboardEvent } from 'react';
import { describe, expect, it, vi } from 'vitest';
import { usePickerSelection } from './usePickerSelection';

function setup(initial: string[]) {
  const { result, rerender } = renderHook(
    ({ options }) => ({ options, ...usePickerSelection(options, (option) => option) }),
    { initialProps: { options: initial } },
  );
  return {
    chosen: () => result.current.options[result.current.current],
    result,
    show: (options: string[]) => {
      rerender({ options });
    },
    press: (key: string) => {
      act(() => {
        result.current.moveWithKey({ key, preventDefault: vi.fn() } as unknown as KeyboardEvent);
      });
    },
  };
}

describe('usePickerSelection', () => {
  it('starts at the first option and moves with the keys within the list', () => {
    const { chosen, press, result } = setup(['a', 'b', 'c']);
    expect(chosen()).toBe('a');

    press('ArrowDown');
    expect(chosen()).toBe('b');
    press('PageDown');
    expect(chosen()).toBe('c');
    press('PageUp');
    expect(chosen()).toBe('a');
    press('x');
    expect(chosen()).toBe('a');

    press('ArrowDown');
    act(() => {
      result.current.reset();
    });
    expect(chosen()).toBe('a');
  });

  it('stays at the option the user moved to when the list changes', () => {
    const { chosen, press, show } = setup(['a', 'b', 'c']);
    press('ArrowDown');

    show(['new', 'a', 'b', 'c']);
    expect(chosen()).toBe('b');
    press('ArrowDown');
    expect(chosen()).toBe('c');

    show(['new', 'a']);
    expect(chosen()).toBe('a');
  });

  it('takes the first option of a list that loads or changes before the user moved', () => {
    const { chosen, show, result } = setup([]);
    expect(result.current.current).toBe(-1);

    show(['b', 'c']);
    expect(chosen()).toBe('b');
    show(['a', 'b', 'c']);
    expect(chosen()).toBe('a');
  });
});
