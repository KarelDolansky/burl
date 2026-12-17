import type { GitRef } from '../api/history';

export type BranchTreeRow =
  | {
      kind: 'section';
      /** Unique among the rows; also the key of its collapsed state. */
      key: string;
      label: string;
      count: number;
      depth: number;
      collapsed: boolean;
    }
  | {
      kind: 'ref';
      /** Unique among the rows: a favourite is listed twice (under Favourites and in its section). */
      key: string;
      ref: GitRef;
      /** Name shown: without the remote under its remote's group. */
      label: string;
      depth: number;
      favourite: boolean;
    };

/** Sections collapsed until the user opens them: repositories often have many tags. */
export const initiallyCollapsed: ReadonlySet<string> = new Set(['tags']);

/**
 * The rows of the branch tree (section 5): favourites first, then local branches, remote branches grouped by remote
 * and tags, each by name. A filter keeps the refs whose name contains it (ignoring case) and the sections that still
 * have refs; while filtering every section is open.
 */
export function branchTreeRows(
  refs: readonly GitRef[],
  favourites: readonly string[],
  filter: string,
  collapsed: ReadonlySet<string>,
): BranchTreeRow[] {
  const needle = filter.trim().toLowerCase();
  const shown = needle === '' ? refs : refs.filter((ref) => ref.name.toLowerCase().includes(needle));
  const favourite = new Set(favourites);
  const byName = (a: GitRef, b: GitRef) => a.name.localeCompare(b.name);
  const isOpen = (key: string) => needle !== '' || !collapsed.has(key);
  const rows: BranchTreeRow[] = [];

  const section = (
    key: string,
    label: string,
    items: readonly GitRef[],
    depth: number,
    labelOf = (ref: GitRef) => ref.name,
  ) => {
    if (items.length === 0) {
      return;
    }
    rows.push({ kind: 'section', key, label, count: items.length, depth, collapsed: !isOpen(key) });
    if (isOpen(key)) {
      for (const ref of items) {
        rows.push({
          kind: 'ref',
          key: `${key}:${ref.fullName}`,
          ref,
          label: labelOf(ref),
          depth: depth + 1,
          favourite: favourite.has(ref.fullName),
        });
      }
    }
  };

  const byFullName = new Map(shown.map((ref) => [ref.fullName, ref]));
  section(
    'favourites',
    'Favourites',
    favourites.flatMap((name) => byFullName.get(name) ?? []),
    0,
  );
  section('local', 'Local', shown.filter((ref) => ref.kind === 'Branch').sort(byName), 0);

  const remotes = new Map<string, GitRef[]>();
  for (const ref of shown.filter((ref) => ref.kind === 'RemoteBranch')) {
    const remote = ref.name.split('/', 1)[0] ?? ref.name;
    remotes.set(remote, [...(remotes.get(remote) ?? []), ref]);
  }
  const remoteCount = [...remotes.values()].reduce((count, items) => count + items.length, 0);
  if (remoteCount > 0) {
    rows.push({
      kind: 'section',
      key: 'remote',
      label: 'Remote',
      count: remoteCount,
      depth: 0,
      collapsed: !isOpen('remote'),
    });
    if (isOpen('remote')) {
      for (const [remote, items] of [...remotes].sort(([a], [b]) => a.localeCompare(b))) {
        section(`remote/${remote}`, remote, items.sort(byName), 1, (ref) =>
          ref.name.slice(remote.length + 1),
        );
      }
    }
  }

  section('tags', 'Tags', shown.filter((ref) => ref.kind === 'Tag').sort(byName), 0);
  return rows;
}
