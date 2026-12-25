import type { ChangedFile, FileChange, StatusEntry } from '../api/repositories';
import type { components } from '../api/schema';
import { withinPaths } from './scope';

export type ConflictKind = NonNullable<components['schemas']['ConflictKind']>;

export type ChangeGroupId = 'conflicts' | 'staged' | 'unstaged' | 'untracked' | 'revision' | 'commit';

/** What the badge shows: a change of a tracked path, a conflict, or an untracked path. */
export type ChangeType = Exclude<FileChange, 'Unmodified' | 'Unmerged'> | 'Conflict' | 'Untracked';

export interface ChangeItem {
  /** Unique within the list: group and path. */
  key: string;
  group: ChangeGroupId;
  path: string;
  /** Source path of a rename or copy in this group. */
  originalPath: string | null;
  type: ChangeType;
  /** A collapsed untracked directory (path ends with `/`). */
  isDirectory: boolean;
  /** Path of the expanded untracked directory this file was listed under. */
  parent?: string;
  /** The revision the working tree is compared with (group `revision`). */
  revision?: { rev: string; label: string };
  /** The commit that made the change and its first parent, null for a root commit (group `commit`). */
  commit?: { id: string; parent: string | null };
  /** Which sides changed or deleted the path (group `conflicts`). */
  conflict?: ConflictKind;
  /** The object ids of HEAD's and the incoming version, where the side has the file (group `conflicts`). */
  conflictObjects?: { head: string | null; incoming: string | null };
  /** The versions in conflict are commits of a submodule (group `conflicts`). */
  isSubmodule?: boolean;
}

export interface ChangeGroup {
  id: ChangeGroupId;
  label: string;
  items: ChangeItem[];
}

/** The paths a write on the item changes: a rename is the new file and the deletion of the old one. */
export function pathsOf(item: ChangeItem): string[] {
  return item.type === 'Renamed' && item.originalPath !== null ? [item.path, item.originalPath] : [item.path];
}

const labels: Record<ChangeGroupId, string> = {
  conflicts: 'Conflicts',
  staged: 'Staged',
  unstaged: 'Unstaged',
  untracked: 'Untracked',
  revision: 'Changes',
  commit: 'Files',
};

const order: ChangeGroupId[] = ['conflicts', 'staged', 'unstaged', 'untracked'];

function item(
  group: ChangeGroupId,
  entry: StatusEntry,
  type: ChangeType,
  originalPath: string | null,
): ChangeItem {
  return {
    key: `${group}:${entry.path}`,
    group,
    path: entry.path,
    originalPath,
    type,
    isDirectory: entry.isDirectory === true,
    ...(entry.conflict !== null && entry.conflict !== undefined
      ? {
          conflict: entry.conflict,
          conflictObjects: { head: entry.indexObject ?? null, incoming: entry.theirsObject ?? null },
          isSubmodule: entry.submodule !== null && entry.submodule !== undefined,
        }
      : {}),
  };
}

function changeType(change: FileChange | undefined): ChangeType | null {
  return change === undefined || change === 'Unmodified' || change === 'Unmerged' ? null : change;
}

/**
 * Splits status entries into the groups of the Changes view. A path changed in the index and again in the
 * working tree appears under Staged and under Unstaged. A rename belongs to the side that renamed it.
 * Empty groups are left out; paths keep git's order.
 */
export function groupChanges(entries: readonly StatusEntry[]): ChangeGroup[] {
  const byGroup: Record<ChangeGroupId, ChangeItem[]> = {
    conflicts: [],
    staged: [],
    unstaged: [],
    untracked: [],
    revision: [],
    commit: [],
  };

  for (const entry of entries) {
    switch (entry.kind) {
      case 'Unmerged':
        byGroup.conflicts.push(item('conflicts', entry, 'Conflict', null));
        break;
      case 'Untracked':
        byGroup.untracked.push(item('untracked', entry, 'Untracked', null));
        break;
      case 'Changed':
      case 'RenamedOrCopied': {
        const original = entry.originalPath ?? null;
        const staged = changeType(entry.index);
        const unstaged = changeType(entry.worktree);
        if (staged !== null) {
          byGroup.staged.push(
            item('staged', entry, staged, staged === 'Renamed' || staged === 'Copied' ? original : null),
          );
        }
        if (unstaged !== null) {
          byGroup.unstaged.push(
            item(
              'unstaged',
              entry,
              unstaged,
              unstaged === 'Renamed' || unstaged === 'Copied' ? original : null,
            ),
          );
        }
        break;
      }
      case 'Ignored':
        break;
    }
  }

  return order
    .filter((id) => byGroup[id].length > 0)
    .map((id) => ({ id, label: labels[id], items: byGroup[id] }));
}

/**
 * Inserts the files of expanded untracked directories after their directory, keyed as untracked items. Directories
 * whose files are not loaded yet stay as they are.
 */
export function expandUntracked(
  groups: ChangeGroup[],
  files: ReadonlyMap<string, readonly string[]>,
): ChangeGroup[] {
  return groups.map((group) =>
    group.id !== 'untracked'
      ? group
      : {
          ...group,
          items: group.items.flatMap((item) => [
            item,
            ...(files.get(item.path) ?? []).map((path): ChangeItem => ({
              key: `untracked:${path}`,
              group: 'untracked',
              path,
              originalPath: null,
              type: 'Untracked',
              isDirectory: false,
              parent: item.path,
            })),
          ]),
        },
  );
}

/** The files that differ between a revision and the working tree, as the single group of the Changes view. */
export function revisionGroup(
  files: readonly ChangedFile[],
  revision: { rev: string; label: string },
): ChangeGroup[] {
  if (files.length === 0) {
    return [];
  }
  return [
    {
      id: 'revision',
      label: `Since ${revision.label}`,
      items: files.map((file) => ({
        key: `revision:${file.path}`,
        group: 'revision',
        path: file.path,
        originalPath: file.originalPath ?? null,
        type: file.type === 'Unmerged' ? 'Conflict' : file.type,
        isDirectory: false,
        revision,
      })),
    },
  ];
}

/** Keeps the items within the paths (also by their original path); empty groups are left out. */
export function limitToPaths(groups: ChangeGroup[], paths: readonly string[]): ChangeGroup[] {
  if (paths.length === 0) {
    return groups;
  }
  return groups
    .map((group) => ({
      ...group,
      items: group.items.filter(
        (item) =>
          withinPaths(item.path, paths) ||
          (item.originalPath !== null && withinPaths(item.originalPath, paths)),
      ),
    }))
    .filter((group) => group.items.length > 0);
}

/** The single letter of a change badge. */
export function badgeLetter(type: ChangeType): string {
  switch (type) {
    case 'Modified':
      return 'M';
    case 'Added':
      return 'A';
    case 'Deleted':
      return 'D';
    case 'Renamed':
      return 'R';
    case 'Copied':
      return 'C';
    case 'TypeChanged':
      return 'T';
    case 'Conflict':
      return 'U';
    case 'Untracked':
      return '?';
  }
}

/** Splits a repository path into file name and parent directory (without the trailing slash). */
export function splitPath(path: string): { name: string; directory: string } {
  const trimmed = path.endsWith('/') ? path.slice(0, -1) : path;
  const slash = trimmed.lastIndexOf('/');
  return slash < 0
    ? { name: trimmed, directory: '' }
    : { name: trimmed.slice(slash + 1), directory: trimmed.slice(0, slash) };
}
