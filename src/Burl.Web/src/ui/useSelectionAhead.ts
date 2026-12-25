import { useEffect, useEffectEvent, useRef, useState } from 'react';

/** Moves closer together than this are a held key; a pause this long ends it. */
export const pauseMs = 120;

/**
 * Lets the selection of a list run ahead of what is shown for it. A single move is shown at once. Moves of a held key
 * only set `ahead`, and the last of them is shown when they pause: rows that are only passed load nothing, and the
 * address stays below the 100 changes in 10 seconds after which WebKit refuses them with an error.
 * A pending move is dropped when `shown` or the address changes from elsewhere: the address changes first and the page
 * follows with the next rendering, so a move shown in between would replace the page just opened.
 */
export function useSelectionAhead<T>(
  shown: string | null,
  show: (target: T) => void,
): { ahead: T | null; move: (target: T) => void } {
  const [pending, setPending] = useState<{ target: T; from: string | null; address: string } | null>(null);
  const lastMove = useRef(Number.NEGATIVE_INFINITY);
  const current = pending !== null && pending.from === shown ? pending : null;

  const onPause = useEffectEvent(() => {
    setPending(null);
    if (current !== null && current.address === window.location.href) {
      show(current.target);
    }
  });
  useEffect(() => {
    if (pending === null) {
      return;
    }
    const timer = setTimeout(() => {
      onPause();
    }, pauseMs);
    return () => {
      clearTimeout(timer);
    };
  }, [pending]);

  const move = (target: T) => {
    const now = performance.now();
    const held = now - lastMove.current < pauseMs;
    lastMove.current = now;
    if (held) {
      setPending({ target, from: shown, address: window.location.href });
    } else {
      setPending(null);
      show(target);
    }
  };
  return { ahead: current?.target ?? null, move };
}
