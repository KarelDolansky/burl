/**
 * The row a key moves to in a list of `count` rows from `current` (-1: none): arrows and J/K by one, Page Up and
 * Page Down by `pageSize`, Home and End to the ends. With nothing selected, moving down starts at the first row and
 * moving up at the last. Returns null for other keys, with a modifier, or in an empty list.
 */
export function listMoveTarget(
  event: { key: string; ctrlKey: boolean; altKey: boolean; metaKey: boolean },
  current: number,
  count: number,
  pageSize = 10,
): number | null {
  if (count === 0 || event.ctrlKey || event.altKey || event.metaKey) {
    return null;
  }
  const none = current < 0;
  const targets: Record<string, number> = {
    ArrowDown: none ? 0 : current + 1,
    j: none ? 0 : current + 1,
    ArrowUp: none ? count - 1 : current - 1,
    k: none ? count - 1 : current - 1,
    PageDown: none ? 0 : current + pageSize,
    PageUp: none ? 0 : current - pageSize,
    Home: 0,
    End: count - 1,
  };
  const target = targets[event.key];
  return target === undefined ? null : Math.max(0, Math.min(target, count - 1));
}
