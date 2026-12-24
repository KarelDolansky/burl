import { useQuery } from '@tanstack/react-query';
import { useCallback, useMemo } from 'react';
import type { CompareMode } from '../api/branches';
import { fetchRefs, type CommitSummary } from '../api/history';
import { queryKeys } from '../api/queryKeys';
import { CommitList } from '../history/CommitList';
import { laneCount, maxDrawnLanes } from '../history/graphGeometry';
import { refLabelsByCommit } from '../history/refLabels';
import { useHistory } from '../history/useHistory';
import { ErrorMessage } from '../ui/ErrorMessage';
import { useNow } from '../ui/useNow';
import { commitRange } from './compareUrl';

/** The commits of a comparison (see `commitRange`) with their graph. */
export function CompareCommits({
  repoId,
  a,
  b,
  mode,
  selectedId,
  onSelect,
}: {
  repoId: string;
  a: string;
  b: string;
  mode: CompareMode;
  selectedId: string | null;
  onSelect: (id: string) => void;
}) {
  const query = useMemo(() => ({ ref: [commitRange(a, b, mode)] }), [a, b, mode]);
  const history = useHistory(repoId, query);
  const refs = useQuery({ queryKey: queryKeys.refs(repoId), queryFn: () => fetchRefs(repoId) });
  const labels = useMemo(() => refLabelsByCommit(refs.data ?? [], null), [refs.data]);
  const lanes = useMemo(
    () => Math.min(maxDrawnLanes, history.graph === null ? 0 : laneCount(history.graph)),
    [history.graph],
  );
  const now = useNow();
  const { loadMore } = history;
  const onLoadMore = useCallback(() => {
    void loadMore();
  }, [loadMore]);

  if (!history.loaded && history.error === null) {
    return <p className="p-pad text-muted">Loading the commits…</p>;
  }
  if (history.error === null && history.commits.length === 0) {
    return <p className="p-pad text-muted">No commits in this range.</p>;
  }
  return (
    <>
      {history.error !== null && (
        <div className="p-pad">
          <ErrorMessage error={history.error} />
        </div>
      )}
      {history.loaded && (
        <CommitList
          viewList
          commits={history.commits}
          graph={history.graph}
          lanes={lanes}
          labels={labels}
          selectedId={selectedId}
          more={history.more}
          onLoadMore={onLoadMore}
          onSelect={(commit: CommitSummary) => {
            onSelect(commit.id);
          }}
          now={now}
        />
      )}
    </>
  );
}
