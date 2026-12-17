import type { TreeEntry, TreeListing } from '../api/files';

/** A visible row of the file tree. */
export interface TreeRow {
  entry: TreeEntry;
  depth: number;
  /** A directory whose entries are shown (or are loading). */
  expanded: boolean;
  /** An expanded directory whose listing has not arrived yet. */
  loading: boolean;
}

/**
 * The rows of the tree, depth first: the entries of the top listing, and below each expanded directory the entries
 * of its listing once loaded.
 */
export function treeRows(
  listings: ReadonlyMap<string, TreeListing>,
  expanded: ReadonlySet<string>,
): TreeRow[] {
  const rows: TreeRow[] = [];
  const add = (dir: string, depth: number) => {
    for (const entry of listings.get(dir)?.entries ?? []) {
      const isExpanded = entry.kind === 'Directory' && expanded.has(entry.path);
      rows.push({ entry, depth, expanded: isExpanded, loading: isExpanded && !listings.has(entry.path) });
      if (isExpanded) {
        add(entry.path, depth + 1);
      }
    }
  };
  add('', 0);
  return rows;
}

/** The directory that contains `path`; empty at the top. */
export function parentOf(path: string): string {
  const slash = path.lastIndexOf('/');
  return slash < 0 ? '' : path.slice(0, slash);
}
