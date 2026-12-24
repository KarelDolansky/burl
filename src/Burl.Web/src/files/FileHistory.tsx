import { useInfiniteQuery, useQuery } from '@tanstack/react-query';
import { useCallback, useMemo, useState } from 'react';
import { streamFileHistory, type FileRevision } from '../api/files';
import { fetchRefs } from '../api/history';
import { queryKeys } from '../api/queryKeys';
import { ChangeDiff } from '../changes/ChangeDiff';
import { commitFiles } from '../history/commitFiles';
import { CommitList } from '../history/CommitList';
import { morePages } from '../history/morePages';
import { refLabelsByCommit } from '../history/refLabels';
import { ErrorMessage } from '../ui/ErrorMessage';
import { SplitPane } from '../ui/SplitPane';
import { useNow } from '../ui/useNow';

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
 * The commits that changed a file, page by page. The rows of a page show while git is still searching for the rest of
 * it: in a large repository the oldest commits of a file can take seconds.
 */
function useFileHistory(repoId: string, commit: string, path: string) {
  const [arriving, setArriving] = useState<{ key: string; skip: number; revisions: FileRevision[] }>({
    key: '',
    skip: 0,
    revisions: [],
  });
  const key = `${repoId}\n${commit}\n${path}`;
  const pages = useInfiniteQuery({
    queryKey: queryKeys.fileHistory(repoId, commit, path),
    queryFn: async ({ pageParam: skip, signal }) => {
      let revisions: FileRevision[] = [];
      for await (const batch of streamFileHistory(repoId, commit, path, skip, pageSize, signal)) {
        revisions = [...revisions, ...batch];
        const received = { key, skip, revisions };
        // A repeated request must not take back rows its failed predecessor has shown.
        setArriving((shown) =>
          shown.key === key && shown.skip === skip && shown.revisions.length > received.revisions.length
            ? shown
            : received,
        );
      }
      return revisions;
    },
    initialPageParam: 0,
    getNextPageParam: (last, all) =>
      last.length < pageSize ? undefined : all.reduce((count, page) => count + page.length, 0),
    staleTime: Number.POSITIVE_INFINITY,
  });
  const revisions = useMemo(() => {
    const complete = pages.data?.pages.flat() ?? [];
    return arriving.key === key && arriving.skip === complete.length
      ? [...complete, ...arriving.revisions]
      : complete;
  }, [pages.data, arriving, key]);
  const { error, fetchNextPage } = pages;
  const loadMore = useCallback(() => {
    void fetchNextPage();
  }, [fetchNextPage]);
  return { revisions, error, more: morePages(pages), loadMore };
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
  const { revisions, error, more, loadMore } = useFileHistory(repoId, commit, path);
  const refs = useQuery({ queryKey: queryKeys.refs(repoId), queryFn: () => fetchRefs(repoId) });
  const labels = useMemo(() => refLabelsByCommit(refs.data ?? [], null), [refs.data]);
  const commits = useMemo(() => revisions.map((revision) => revision.commit), [revisions]);
  const now = useNow();
  const selected = revisions.find((revision) => revision.commit.id === selectedId);

  const list = (
    <>
      {error !== null && (
        <div className="p-pad">
          <ErrorMessage error={error} />
        </div>
      )}
      {error === null && more === 'none' && commits.length === 0 && (
        <p className="p-pad text-muted">No commits.</p>
      )}
      {(commits.length > 0 || more !== 'none') && (
        <CommitList
          commits={commits}
          graph={null}
          lanes={0}
          labels={labels}
          selectedId={selectedId}
          more={more}
          onLoadMore={loadMore}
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
