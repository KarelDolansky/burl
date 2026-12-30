import { useLayoutEffect, useRef, type RefObject } from 'react';

/** For the element that scrolls: it starts from the top again whenever the search changes. */
export function useScrollToTop<T extends HTMLElement>(search: string): RefObject<T | null> {
  const scroller = useRef<T>(null);
  useLayoutEffect(() => {
    if (scroller.current !== null) {
      scroller.current.scrollTop = 0;
    }
  }, [search]);
  return scroller;
}
