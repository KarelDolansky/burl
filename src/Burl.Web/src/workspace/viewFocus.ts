import { useLayoutEffect, type RefObject } from 'react';

/** Navigation state of a view opened by its shortcut: the view takes the focus. */
export const focusViewState = { focusView: true } as const;

export function isFocusViewState(state: unknown): boolean {
  return typeof state === 'object' && state !== null && 'focusView' in state;
}

/** Moves the focus to the main list of the view in `main`, or to `main` until the list is there. */
export function focusView(main: HTMLElement): void {
  (main.querySelector<HTMLElement>('[data-view-list]') ?? main).focus({ preventScroll: true });
}

/**
 * For the main list of a view, which carries `data-view-list`: takes the focus over from the view's `<main>` when the
 * list appears (`shown`).
 */
export function useViewList(list: RefObject<HTMLElement | null>, shown = true): void {
  useLayoutEffect(() => {
    const element = list.current;
    if (shown && element !== null && element.closest('main') === document.activeElement) {
      element.focus({ preventScroll: true });
    }
  }, [list, shown]);
}
