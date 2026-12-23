import { pathsOf, type ChangeItem } from './changeGroups';

/** Several selected items. It holds only while `active`, the item whose diff is shown, is still the selected one. */
export interface MultiSelection {
  active: string;
  /** Where a range starts (Shift+click, Shift+arrows). */
  anchor: string;
  keys: ReadonlySet<string>;
}

/** The selected items in the order shown: those of `multi` while its active item is selected, else that item alone. */
export function selectedItems(
  shown: readonly ChangeItem[],
  activeKey: string | null,
  multi: MultiSelection | null,
): ChangeItem[] {
  const keys = multi !== null && multi.active === activeKey ? multi.keys : new Set([activeKey]);
  return shown.filter((item) => keys.has(item.key));
}

/** Selects from the start of the range to `target`, which becomes the active item. */
export function extendTo(
  shown: readonly ChangeItem[],
  activeKey: string | null,
  multi: MultiSelection | null,
  target: ChangeItem,
): MultiSelection {
  const anchor = multi !== null && multi.active === activeKey ? multi.anchor : (activeKey ?? target.key);
  const start = shown.findIndex((item) => item.key === anchor);
  const end = shown.findIndex((item) => item.key === target.key);
  const range = start < 0 ? [target] : shown.slice(Math.min(start, end), Math.max(start, end) + 1);
  return {
    active: target.key,
    anchor: start < 0 ? target.key : anchor,
    keys: new Set(range.map((item) => item.key)),
  };
}

/**
 * Adds `target` to the selection, or takes it out. An added item becomes the active one; taking the active item out
 * hands that over to the nearest item left. The last item stays selected.
 */
export function toggleItem(
  shown: readonly ChangeItem[],
  activeKey: string | null,
  multi: MultiSelection | null,
  target: ChangeItem,
): MultiSelection {
  const keys = new Set(selectedItems(shown, activeKey, multi).map((item) => item.key));
  if (!keys.has(target.key)) {
    return { active: target.key, anchor: target.key, keys: keys.add(target.key) };
  }
  if (keys.size === 1) {
    return { active: target.key, anchor: target.key, keys };
  }
  keys.delete(target.key);
  const index = shown.findIndex((item) => item.key === target.key);
  const isLeft = (item: ChangeItem) => keys.has(item.key);
  const nearest = shown.slice(index + 1).find(isLeft) ?? shown.slice(0, index).findLast(isLeft);
  const active = target.key === activeKey || activeKey === null ? (nearest?.key ?? target.key) : activeKey;
  return { active, anchor: active, keys };
}

/** The paths a write on the items changes: a selected untracked directory covers its files. */
export function pathsOfAll(items: readonly ChangeItem[]): string[] {
  const directories = new Set(items.filter((item) => item.isDirectory).map((item) => item.path));
  return [
    ...new Set(
      items.filter((item) => item.parent === undefined || !directories.has(item.parent)).flatMap(pathsOf),
    ),
  ];
}

/** The item to select after `leaving` are gone from the list: the next one shown after `from`, else the previous one. */
export function neighbourOf(
  shown: readonly ChangeItem[],
  from: ChangeItem,
  leaving: readonly ChangeItem[],
): ChangeItem | undefined {
  const paths = new Set(leaving.map((item) => item.path));
  const stays = (item: ChangeItem) =>
    !paths.has(item.path) && (item.parent === undefined || !paths.has(item.parent));
  const index = shown.findIndex((item) => item.key === from.key);
  return shown.slice(index + 1).find(stays) ?? shown.slice(0, Math.max(index, 0)).findLast(stays);
}

/** Why the changes of the items cannot be stashed on their own, or null. */
export function stashBlocker(
  items: readonly ChangeItem[],
  repository: { hasCommits: boolean; hasConflicts: boolean },
): string | null {
  if (!repository.hasCommits) {
    return 'The repository has no commits yet.';
  }
  if (repository.hasConflicts) {
    return 'Git cannot stash while conflicts are left to resolve.';
  }
  if (items.some((item) => item.group === 'staged' && (item.type === 'Deleted' || item.type === 'Renamed'))) {
    return 'Git cannot stash a staged deletion or rename on its own. Unstage it first.';
  }
  return null;
}
