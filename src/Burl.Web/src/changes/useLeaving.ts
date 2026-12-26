import { useState } from 'react';
import type { ChangeItem } from './changeGroups';

const none: readonly ChangeItem[] = [];

/**
 * The changes that writes still running take out of the list: they are shown until the status is read again, but the
 * selection passes over them and another key press leaves them alone.
 *
 * @param items The changes of the list.
 * @param busy Whether a write or a read of the status runs; afterwards nothing leaves, also when a write failed.
 */
export function useLeaving(
  items: readonly ChangeItem[],
  busy: boolean,
): { leaving: readonly ChangeItem[]; add: (items: readonly ChangeItem[]) => void } {
  const [leaving, setLeaving] = useState(none);
  if (leaving.length > 0) {
    const listed = new Set(busy ? items.map((item) => item.key) : []);
    const left = leaving.filter((item) => listed.has(item.key));
    if (left.length < leaving.length) {
      setLeaving(left);
    }
  }
  return {
    leaving,
    add: (added) => {
      setLeaving((current) => [...current, ...added]);
    },
  };
}
