import { useQuery } from '@tanstack/react-query';
import { useMemo, useState } from 'react';
import { fetchCommit } from '../api/history';
import { queryKeys } from '../api/queryKeys';
import { usePreferences } from '../app/usePreferences';
import { ChangeDiff } from '../changes/ChangeDiff';
import { flatRows, treeRows, visibleItems } from '../changes/changeRows';
import type { Direction } from '../diff/navigation';
import { ErrorMessage } from '../ui/ErrorMessage';
import { PaneHeader } from '../ui/PaneHeader';
import { commitFiles } from './commitFiles';

/**
 * The diff of one file of a commit against the commit's first parent, in place of the commit list. F7 at the last
 * change goes on to the next file in the order of the commit's file list (all directories open in the tree layout).
 */
export function CommitFileDiff({
  repoId,
  commitId,
  path,
  onOpen,
  onClose,
}: {
  repoId: string;
  commitId: string;
  path: string;
  onOpen: (path: string) => void;
  onClose: () => void;
}) {
  const commit = useQuery({
    queryKey: queryKeys.commit(repoId, commitId),
    queryFn: () => fetchCommit(repoId, commitId),
    staleTime: Number.POSITIVE_INFINITY,
  });
  const { preferences } = usePreferences();
  const tree = preferences?.changeListLayout === 'Tree';
  const items = useMemo(() => {
    const { groups } = commitFiles(commitId, commit.data?.parents[0] ?? null, commit.data?.files ?? []);
    return visibleItems(tree ? treeRows(groups, new Set()) : flatRows(groups));
  }, [commitId, commit.data, tree]);
  const [entry, setEntry] = useState<{ key: string; at: 'first' | 'last' } | null>(null);
  const item = items.find((candidate) => candidate.path === path);

  const navigateFile = (direction: Direction) => {
    const target = item === undefined ? undefined : items[items.indexOf(item) + direction];
    if (target === undefined) {
      return false;
    }
    setEntry({ key: target.key, at: direction === 1 ? 'first' : 'last' });
    onOpen(target.path);
    return true;
  };

  return (
    <section aria-label="Diff of the commit file" className="flex min-h-0 flex-1 flex-col">
      <PaneHeader title="Diff" detail={`${commitId.slice(0, 7)} · ${path}`}>
        <button
          type="button"
          className="h-5 rounded-ui border border-border bg-bg px-2 hover:bg-hover"
          onClick={onClose}
        >
          Back to the commits
        </button>
      </PaneHeader>
      {commit.error !== null && (
        <div className="p-pad">
          <ErrorMessage error={commit.error} />
        </div>
      )}
      {commit.data !== undefined && item === undefined && (
        <p className="p-pad text-muted">This commit does not change {path}.</p>
      )}
      {item !== undefined && (
        <ChangeDiff
          key={item.key}
          repoId={repoId}
          item={item}
          hasCommits
          entry={entry?.key === item.key ? entry.at : null}
          onNavigateFile={navigateFile}
        />
      )}
    </section>
  );
}
