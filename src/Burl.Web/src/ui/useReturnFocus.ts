import { useLayoutEffect, useState, type RefObject } from 'react';

/** What had the focus before each open dialog. */
const origins = new WeakMap<Element, Element>();

/** `element`, or what had the focus before the dialog it was in, for an element that is gone with that dialog. */
function connectedOrigin(element: Element | null | undefined): Element | null {
  let origin = element ?? null;
  while (origin !== null && !origin.isConnected) {
    const dialog: Element | null = origin.closest('[aria-modal="true"]');
    origin = (dialog === null ? undefined : origins.get(dialog)) ?? null;
  }
  return origin;
}

/**
 * Gives the focus back to what had it before the dialog `panel` when the dialog closes, unless its caller or another
 * dialog took the focus.
 */
export function useReturnFocus(panel: RefObject<HTMLElement | null>): void {
  const [origin] = useState(() => document.activeElement);
  useLayoutEffect(() => {
    const dialog = panel.current;
    if (dialog === null || origin === null) {
      return;
    }
    origins.set(dialog, origin);
    return () => {
      queueMicrotask(() => {
        const target = connectedOrigin(origin);
        if (
          !dialog.isConnected &&
          document.activeElement === document.body &&
          target instanceof HTMLElement
        ) {
          target.focus({ preventScroll: true });
        }
      });
    };
  }, [panel, origin]);
}
