import { useInfiniteQuery, useQuery } from '@tanstack/react-query';
import { useCallback, useMemo } from 'react';
import { fetchFileHistory, type FileRevision } from '../api/files';
import { fetchRefs } from '../api/history';
import { queryKeys } from '../api/queryKeys';
import { ChangeDiff } from '../changes/ChangeDiff';
import { commitFiles } from '../history/commitFiles';
import { CommitList } from '../history/CommitList';
import { refLabelsByCommit } from '../history/refLabels';
import { ErrorMessage } from '../ui/ErrorMessage';
import { SplitPane } from '../ui/SplitPane';

const pageSize = 100;

/** The diff of the file in one revision of its history, against the commit's first parent. */
function RevisionDiff({ repoId, revision }: { repoId: string; revision: FileRevision }) {
  const item = useMemo(() => {
    const { groups } = commitFiles(revision.commit.id, revision.commit.parents[0] ?? null, [
      {
        type: revision.change,
        path: revision.path,
        originalPath: revision.previousPath,
        similarity: null,
        additions: null,
        deletions: null,
      },
    ]);
    return groups[0]?.items[0];
  }, [revision]);
  if (item === undefined) {
    return null;
  }
  return (
    <section aria-label="Diff of the revision" className="flex min-h-0 flex-1 flex-col">
      <ChangeDiff
        key={`${revision.commit.id}:${revision.path}`}
        repoId={repoId}
        item={item}
        hasCommits
        entry={null}
        onNavigateFile={() => false}
      />
    </section>
  );
}

/**
 * The commits that changed a file, following renames (merge commits are not listed, as with `git log --follow`), and
 * the file's diff in the selected one.
 */
export function FileHistory({
  repoId,
  commit,
  path,
  selectedId,
  onSelect,
}: {
  repoId: string;
  /** The commit the history starts from. */
  commit: string;
  path: string;
  selectedId: string | null;
  onSelect: (id: string) => void;
}) {
  const pages = useInfiniteQuery({
    queryKey: queryKeys.fileHistory(repoId, commit, path),
    queryFn: ({ pageParam, signal }) => fetchFileHistory(repoId, commit, path, pageParam, pageSize, signal),
    initialPageParam: 0,
    getNextPageParam: (last, all) =>
      last.hasMore ? all.reduce((count, page) => count + page.revisions.length, 0) : undefined,
    staleTime: Number.POSITIVE_INFINITY,
  });
  const refs = useQuery({ queryKey: queryKeys.refs(repoId), queryFn: () => fetchRefs(repoId) });
  const labels = useMemo(() => refLabelsByCommit(refs.data ?? [], null), [refs.data]);
  const revisions = useMemo(() => pages.data?.pages.flatMap((page) => page.revisions) ?? [], [pages.data]);
  const commits = useMemo(() => revisions.map((revision) => revision.commit), [revisions]);
  const now = useMemo(() => new Date(pages.dataUpdatedAt), [pages.dataUpdatedAt]);
  const selected = revisions.find((revision) => revision.commit.id === selectedId);
  const { fetchNextPage } = pages;
  const onLoadMore = useCallback(() => {
    void fetchNextPage();
  }, [fetchNextPage]);

  const list = (
    <>
      {pages.error !== null && (
        <div className="p-pad">
          <ErrorMessage error={pages.error} />
        </div>
      )}
      {pages.data !== undefined && commits.length === 0 && <p className="p-pad text-muted">No commits.</p>}
      {commits.length > 0 && (
        <CommitList
          commits={commits}
          graph={null}
          lanes={0}
          labels={labels}
          selectedId={selectedId}
          hasMore={pages.hasNextPage}
          loadingMore={pages.isFetchingNextPage}
          onLoadMore={onLoadMore}
          onSelect={(summary) => {
            onSelect(summary.id);
          }}
          now={now}
        />
      )}
    </>
  );

  return (
    <SplitPane
      storageKey="burl.files.historyWidth"
      defaultWidth={420}
      left={list}
      right={
        selected === undefined ? (
          <p className="p-pad text-muted">Select a commit to see how it changed the file.</p>
        ) : (
          <RevisionDiff repoId={repoId} revision={selected} />
        )
      }
    />
  );
}
