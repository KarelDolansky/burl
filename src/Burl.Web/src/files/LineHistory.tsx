import { useInfiniteQuery, useQuery } from '@tanstack/react-query';
import { useCallback, useMemo } from 'react';
import { fetchLineDiff, fetchLineHistory, type PatchHunk } from '../api/files';
import { fetchRefs } from '../api/history';
import { queryKeys } from '../api/queryKeys';
import { CommitList } from '../history/CommitList';
import { refLabelsByCommit } from '../history/refLabels';
import { ErrorMessage } from '../ui/ErrorMessage';
import { PaneHeader } from '../ui/PaneHeader';
import { SplitPane } from '../ui/SplitPane';
import type { LineRange } from './selectionLines';

const pageSize = 100;

const lineClass = {
  Context: '',
  Added: 'bg-add-bg',
  Deleted: 'bg-del-bg',
} as const;

const marker = { Context: ' ', Added: '+', Deleted: '-' } as const;

/** The hunks of the range in one commit, as a unified listing with both line numbers. */
function RangeHunks({ hunks }: { hunks: readonly PatchHunk[] }) {
  return (
    <div data-testid="line-diff" className="min-h-0 flex-1 overflow-auto bg-bg py-1 font-mono text-small">
      {hunks.map((hunk) => (
        <div key={`${String(hunk.oldStart)}:${String(hunk.newStart)}`} className="mb-2">
          <div className="px-pad text-muted">
            @@ -{hunk.oldStart},{hunk.oldCount} +{hunk.newStart},{hunk.newCount} @@
          </div>
          {hunk.lines.map((line, index) => (
            <div key={index} className={`flex whitespace-pre ${lineClass[line.kind]}`}>
              <span className="w-12 shrink-0 pr-2 text-right text-muted select-none">
                {line.oldLine ?? ''}
              </span>
              <span className="w-12 shrink-0 pr-2 text-right text-muted select-none">
                {line.newLine ?? ''}
              </span>
              <span className="w-4 shrink-0 text-muted select-none">{marker[line.kind]}</span>
              <span>{line.text}</span>
            </div>
          ))}
        </div>
      ))}
      {hunks.length === 0 && <p className="px-pad text-muted">git printed no lines for this commit.</p>}
    </div>
  );
}

/**
 * History for selection (section 5): the commits that changed a range of lines (`git log -L`), and how the selected
 * one changed just that range.
 */
export function LineHistory({
  repoId,
  commit,
  path,
  range,
  selectedId,
  onSelect,
}: {
  repoId: string;
  /** The commit whose lines are meant. */
  commit: string;
  path: string;
  range: LineRange;
  selectedId: string | null;
  onSelect: (id: string) => void;
}) {
  const { start, end } = range;
  const pages = useInfiniteQuery({
    queryKey: queryKeys.lineHistory(repoId, commit, path, start, end),
    queryFn: ({ pageParam, signal }) =>
      fetchLineHistory(repoId, commit, path, start, end, pageParam, pageSize, signal),
    initialPageParam: 0,
    getNextPageParam: (last, all) =>
      last.hasMore ? all.reduce((count, page) => count + page.commits.length, 0) : undefined,
    staleTime: Number.POSITIVE_INFINITY,
  });
  const diff = useQuery({
    queryKey: queryKeys.lineDiff(repoId, commit, path, start, end, selectedId ?? ''),
    queryFn: ({ signal }) => fetchLineDiff(repoId, commit, path, start, end, selectedId ?? '', signal),
    enabled: selectedId !== null,
    staleTime: Number.POSITIVE_INFINITY,
  });
  const refs = useQuery({ queryKey: queryKeys.refs(repoId), queryFn: () => fetchRefs(repoId) });
  const labels = useMemo(() => refLabelsByCommit(refs.data ?? [], null), [refs.data]);
  const commits = useMemo(() => pages.data?.pages.flatMap((page) => page.commits) ?? [], [pages.data]);
  const shownEnd = pages.data?.pages[0]?.endLine ?? end;
  const now = useMemo(() => new Date(pages.dataUpdatedAt), [pages.dataUpdatedAt]);
  const selected = commits.find((candidate) => candidate.id === selectedId);
  const { fetchNextPage } = pages;
  const onLoadMore = useCallback(() => {
    void fetchNextPage();
  }, [fetchNextPage]);

  return (
    <SplitPane
      storageKey="burl.files.lineHistoryWidth"
      defaultWidth={420}
      left={
        <>
          <PaneHeader
            title={
              start === shownEnd ? `Line ${String(start)}` : `Lines ${String(start)}–${String(shownEnd)}`
            }
            detail={
              pages.data === undefined
                ? undefined
                : `${String(commits.length)}${pages.hasNextPage ? '+' : ''}`
            }
          />
          {pages.error !== null && (
            <div className="p-pad">
              <ErrorMessage error={pages.error} />
            </div>
          )}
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
      }
      right={
        selected === undefined ? (
          <p className="p-pad text-muted">Select a commit to see how it changed these lines.</p>
        ) : (
          <section aria-label="Diff of the lines" className="flex min-h-0 flex-1 flex-col">
            <PaneHeader title={selected.id.slice(0, 7)} detail={selected.subject} />
            {diff.error !== null && (
              <div className="p-pad">
                <ErrorMessage error={diff.error} />
              </div>
            )}
            {diff.data !== undefined && <RangeHunks hunks={diff.data.hunks} />}
          </section>
        )
      }
    />
  );
}
