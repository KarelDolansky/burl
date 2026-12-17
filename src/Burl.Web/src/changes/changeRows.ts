import { splitPath, type ChangeGroup, type ChangeGroupId, type ChangeItem } from './changeGroups';

/** A row of the change list: a group label, a directory of the tree, or a changed path. */
export type ChangeRow =
  | { kind: 'group'; group: ChangeGroup }
  | {
      kind: 'directory';
      /** Unique within the list: group and directory path. */
      key: string;
      group: ChangeGroupId;
      /** Directory path without a trailing slash; single-child chains are joined (`src/app`). */
      path: string;
      name: string;
      depth: number;
      /** Changed paths below the directory. */
      count: number;
      collapsed: boolean;
    }
  | { kind: 'item'; item: ChangeItem; name: string; detail: string; depth: number };

interface DirectoryNode {
  directories: Map<string, DirectoryNode>;
  items: ChangeItem[];
}

function detailOf(item: ChangeItem, directory: string): string {
  return item.originalPath === null ? directory : `← ${item.originalPath}`;
}

function nameOf(item: ChangeItem): { name: string; directory: string } {
  return splitPath(item.parent === undefined ? item.path : item.path.slice(item.parent.length));
}

function childrenByParent(items: readonly ChangeItem[]): Map<string, ChangeItem[]> {
  const children = new Map<string, ChangeItem[]>();
  for (const item of items) {
    if (item.parent !== undefined) {
      children.set(item.parent, [...(children.get(item.parent) ?? []), item]);
    }
  }
  return children;
}

/** Groups in git's order, each path on one row with its directory beside it. */
export function flatRows(groups: readonly ChangeGroup[]): ChangeRow[] {
  return groups.flatMap<ChangeRow>((group) => [
    { kind: 'group', group },
    ...group.items.map<ChangeRow>((item) => {
      const { name, directory } = nameOf(item);
      return {
        kind: 'item',
        item,
        name,
        detail: detailOf(item, directory),
        depth: item.parent === undefined ? 0 : 1,
      };
    }),
  ]);
}

function countItems(node: DirectoryNode): number {
  return (
    node.items.length + [...node.directories.values()].reduce((total, child) => total + countItems(child), 0)
  );
}

function compareNames(a: string, b: string): number {
  return a < b ? -1 : a > b ? 1 : 0;
}

function treeOf(items: readonly ChangeItem[]): DirectoryNode {
  const root: DirectoryNode = { directories: new Map(), items: [] };
  for (const item of items) {
    const { directory } = splitPath(item.path);
    let node = root;
    for (const segment of directory === '' ? [] : directory.split('/')) {
      let child = node.directories.get(segment);
      if (child === undefined) {
        child = { directories: new Map(), items: [] };
        node.directories.set(segment, child);
      }
      node = child;
    }
    node.items.push(item);
  }
  return root;
}

/**
 * Groups with their paths nested under directories: directories first, then files, each by name (ordinal, like
 * git). A directory with a single subdirectory and no files of its own is joined with it. Collapsed directories
 * (by row key) hide their contents; the files of an expanded untracked directory follow it one level deeper.
 */
export function treeRows(groups: readonly ChangeGroup[], collapsed: ReadonlySet<string>): ChangeRow[] {
  const rows: ChangeRow[] = [];
  for (const group of groups) {
    rows.push({ kind: 'group', group });
    const children = childrenByParent(group.items);
    const emit = (node: DirectoryNode, prefix: string, depth: number) => {
      for (const [segment, start] of [...node.directories].sort(([a], [b]) => compareNames(a, b))) {
        let name = segment;
        let child = start;
        for (
          let only = [...child.directories];
          child.items.length === 0 && only.length === 1;
          only = [...child.directories]
        ) {
          const [next, nested] = only[0] as [string, DirectoryNode];
          name = `${name}/${next}`;
          child = nested;
        }
        const path = `${prefix}${name}`;
        const key = `${group.id}:dir:${path}`;
        const isCollapsed = collapsed.has(key);
        rows.push({
          kind: 'directory',
          key,
          group: group.id,
          path,
          name,
          depth,
          count: countItems(child),
          collapsed: isCollapsed,
        });
        if (!isCollapsed) {
          emit(child, `${path}/`, depth + 1);
        }
      }
      for (const item of [...node.items].sort((a, b) => compareNames(nameOf(a).name, nameOf(b).name))) {
        rows.push({ kind: 'item', item, name: nameOf(item).name, detail: detailOf(item, ''), depth });
        for (const child of children.get(item.path) ?? []) {
          const { name, directory } = nameOf(child);
          rows.push({ kind: 'item', item: child, name, detail: directory, depth: depth + 1 });
        }
      }
    };
    emit(treeOf(group.items.filter((item) => item.parent === undefined)), '', 0);
  }
  return rows;
}

/** The changed paths in the order the list shows them. */
export function visibleItems(rows: readonly ChangeRow[]): ChangeItem[] {
  return rows.flatMap((row) => (row.kind === 'item' ? [row.item] : []));
}
