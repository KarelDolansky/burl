import type { MouseEvent } from 'react';

/**
 * For a button that acts on whatever comes next each time, such as the next commit of a rebase: the second click of a
 * double click is not another order. Keys and separate clicks always act.
 */
export function onSingleClick(action: () => void): (event: MouseEvent) => void {
  return (event) => {
    if (event.detail <= 1) {
      action();
    }
  };
}
