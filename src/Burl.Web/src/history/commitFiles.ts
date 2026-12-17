import type { CommitFileChange } from '../api/history';
import type { LineCounts } from '../changes/ChangeList';
import type { ChangeGroup } from '../changes/changeGroups';

/**
 * The files a commit changes against its first parent (null for a root commit), as the single group of a change
 * list, with their line counts by item key.
 */
export function commitFiles(
  id: string,
  parent: string | null,
  files: readonly CommitFileChange[],
): {
  groups: ChangeGroup[];
  counts: Map<string, LineCounts>;
} {
  const counts = new Map<string, LineCounts>();
  const items = files.map((file) => {
    const key = `commit:${file.path}`;
    if (file.additions !== null && file.deletions !== null) {
      counts.set(key, { additions: file.additions, deletions: file.deletions });
    }
    return {
      key,
      group: 'commit' as const,
      path: file.path,
      originalPath: file.originalPath,
      type: file.type === 'Unmerged' ? ('Conflict' as const) : file.type,
      isDirectory: false,
      commit: { id, parent },
    };
  });
  return { groups: items.length === 0 ? [] : [{ id: 'commit', label: 'Files', items }], counts };
}
