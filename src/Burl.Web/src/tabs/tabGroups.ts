import type { RepositoryInfo } from '../api/repositories';

/** A named, coloured group of repository tabs. */
export interface TabGroup {
  id: string;
  /** Shown on the group's label; may be empty. */
  name: string;
  /** Index of the lane colour (`--lane-0` … `--lane-7`). */
  color: number;
  collapsed: boolean;
}

/** The groups and which group each repository tab belongs to. Replaced on change, so it works as a snapshot. */
export interface TabLayout {
  groups: ReadonlyMap<string, TabGroup>;
  /** Group id by repository id. */
  membership: ReadonlyMap<string, string>;
}

export const emptyLayout: TabLayout = { groups: new Map(), membership: new Map() };

export const groupColorCount = 8;

export const groupColorNames = ['Blue', 'Orange', 'Green', 'Purple', 'Red', 'Teal', 'Brown', 'Grey'];

export function groupColor(color: number): string {
  return `var(--lane-${String(color)})`;
}

/** The group colour faded into the title bar, behind text in `--text`. */
export function groupTint(color: number): string {
  return `color-mix(in srgb, ${groupColor(color)} 22%, transparent)`;
}

export type StripItem =
  | { kind: 'tab'; repository: RepositoryInfo }
  | { kind: 'group'; group: TabGroup; repositories: RepositoryInfo[] };

/**
 * The title bar's items: repositories in their open order, except that a group's tabs stand together where its
 * first tab is.
 */
export function tabStrip(repositories: readonly RepositoryInfo[], layout: TabLayout): StripItem[] {
  const items: StripItem[] = [];
  const placed = new Map<string, RepositoryInfo[]>();
  for (const repository of repositories) {
    const groupId = layout.membership.get(repository.id);
    const group = groupId === undefined ? undefined : layout.groups.get(groupId);
    if (group === undefined) {
      items.push({ kind: 'tab', repository });
      continue;
    }
    const members = placed.get(group.id);
    if (members === undefined) {
      const created = [repository];
      placed.set(group.id, created);
      items.push({ kind: 'group', group, repositories: created });
    } else {
      members.push(repository);
    }
  }
  return items;
}

/** The repositories of the strip in the order shown, a group's tabs together. */
export function stripRepositories(strip: readonly StripItem[]): RepositoryInfo[] {
  return strip.flatMap((item) => (item.kind === 'tab' ? [item.repository] : item.repositories));
}

/** The first lane colour no group uses yet, or else the next one in turn. */
export function nextGroupColor(groups: ReadonlyMap<string, TabGroup>): number {
  const used = new Set([...groups.values()].map((group) => group.color));
  for (let color = 0; color < groupColorCount; color++) {
    if (!used.has(color)) {
      return color;
    }
  }
  return groups.size % groupColorCount;
}
