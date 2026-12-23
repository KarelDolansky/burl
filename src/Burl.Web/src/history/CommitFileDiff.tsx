import { useQuery } from '@tanstack/react-query';
import { fetchCommit } from '../api/history';
import { queryKeys } from '../api/queryKeys';
import { FileDiffPane } from './FileDiffPane';

/** The diff of one file of a commit against the commit's first parent, in place of a list of commits. */
export function CommitFileDiff({
  repoId,
  commitId,
  path,
  backLabel = 'Back to the commits',
  onOpen,
  onClose,
}: {
  repoId: string;
  commitId: string;
  path: string;
  backLabel?: string;
  onOpen: (path: string) => void;
  onClose: () => void;
}) {
  const commit = useQuery({
    queryKey: queryKeys.commit(repoId, commitId),
    queryFn: ({ signal }) => fetchCommit(repoId, commitId, signal),
    staleTime: Number.POSITIVE_INFINITY,
  });
  return (
    <FileDiffPane
      repoId={repoId}
      id={commitId}
      parent={commit.data === undefined ? null : (commit.data.parents[0] ?? null)}
      files={commit.data?.files}
      error={commit.error}
      path={path}
      backLabel={backLabel}
      onOpen={onOpen}
      onClose={onClose}
    />
  );
}
