import { useLayoutEffect, useRef, type RefObject } from 'react';
import { useLocation } from 'react-router';

/**
 * The path of the page on screen, for an action that waited and must not take the user away from another page; `null`
 * once the component that started the action is gone.
 */
export function useShownPath(): RefObject<string | null> {
  const { pathname } = useLocation();
  const shown = useRef<string | null>(pathname);
  useLayoutEffect(() => {
    shown.current = pathname;
    return () => {
      shown.current = null;
    };
  }, [pathname]);
  return shown;
}
