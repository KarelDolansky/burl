import { useQuery } from '@tanstack/react-query';
import { useCallback, useMemo, useRef, useState } from 'react';
import { useParams, useSearchParams } from 'react-router';
import { fetchRefs, type CommitSummary } from '../api/history';
import { queryKeys } from '../api/queryKeys';
import { fetchSummary, listRepositories } from '../api/repositories';
import { useRepositoryAccess } from '../app/repositoryAccess';
import { useBranchActions } from '../branches/useBranchActions';
import { CheckStatus } from '../github/CheckStatus';
import { checksChunkSize, useCommitChecks } from '../github/useCommitChecks';
import { useGitHub } from '../github/useGitHub';
import { useOperationActions } from '../operations/useOperationActions';
import { DismissibleError } from '../ui/DismissibleError';
import { ErrorMessage } from '../ui/ErrorMessage';
import { PaneHeader } from '../ui/PaneHeader';
import { SplitPane } from '../ui/SplitPane';
import { RepositoryOverview } from '../overview/RepositoryOverview';
import { CommitDetail } from './CommitDetail';
import { CommitFileDiff } from './CommitFileDiff';
import { CommitGraphNotice } from './CommitGraphNotice';
import { CommitList, type CommitListHandle } from './CommitList';
import { laneCount, maxDrawnLanes } from './graphGeometry';
import { BranchTree } from './BranchTree';
import { FilterBar } from './FilterBar';
import { logQuery, readFilters, writeFilters, type HistoryFilters } from './historyUrl';
import { refLabelsByCommit } from './refLabels';
import { useHistory } from './useHistory';
import { useHistoryEdit } from './useHistoryEdit';

/**
 * History view (section 5, the Log layout): the branch tree, the filter bar over the commit list with its graph, and
 * the detail of the selected commit (`?commit=`, kept in the URL). The filters live in the URL (`?ref=`, `?path=`,
 * `?author=`, `?since=`, `?until=`, `?text=`); without a ref the list shows all branches, remote branches and tags.
 */
export function HistoryView() {
  const { repoId = '' } = useParams();
  const [search, setSearch] = useSearchParams();
  const filters = useMemo(() => readFilters(search), [search]);
  const query = useMemo(() => logQuery(filters), [filters]);
  const history = useHistory(repoId, query);
  const refs = useQuery({ queryKey: queryKeys.refs(repoId), queryFn: () => fetchRefs(repoId) });
  const summary = useQuery({
    queryKey: queryKeys.summary(repoId),
    queryFn: ({ signal }) => fetchSummary(repoId, signal),
  });
  const [hintDismissed, setHintDismissed] = useState(false);
  const list = useRef<CommitListHandle>(null);
  const selectedId = search.get('commit');
  const repositories = useQuery({ queryKey: queryKeys.repositories, queryFn: listRepositories });
  const hasWorkingTree =
    (repositories.data?.find((repository) => repository.id === repoId)?.workingTree ?? null) !== null;
  const focusList = useCallback(() => {
    list.current?.focus();
  }, []);
  const branchActions = useBranchActions(repoId, hasWorkingTree, focusList);
  const operations = useOperationActions(repoId, hasWorkingTree, focusList);
  const historyEdit = useHistoryEdit(repoId, focusList);
  const { writable } = useRepositoryAccess();
  const gitHub = useGitHub(repoId);
  const [checkedRows, setCheckedRows] = useState({ first: 0, last: checksChunkSize - 1 });
  const checks = useCommitChecks(repoId, gitHub.repository !== null, history.commits, checkedRows);
  const { onShown } = history;
  const onVisibleRange = useCallback(
    (first: number, last: number) => {
      onShown(last + 1);
      const next = {
        first: Math.floor(first / checksChunkSize) * checksChunkSize,
        last: (Math.floor(last / checksChunkSize) + 1) * checksChunkSize - 1,
      };
      setCheckedRows((current) =>
        current.first === next.first && current.last === next.last ? current : next,
      );
    },
    [onShown],
  );
  const detachedHead = summary.data?.branch.isDetached === true ? summary.data.branch.commit : null;
  const labels = useMemo(() => refLabelsByCommit(refs.data ?? [], detachedHead), [refs.data, detachedHead]);
  const resetAction = (commitId: string, short: string) => {
    const branch = summary.data?.branch;
    const head = branch?.commit ?? null;
    const reason = !hasWorkingTree
      ? 'The repository has no working tree.'
      : summary.data?.operation !== null
        ? 'Another operation is in progress.'
        : head === commitId
          ? 'It already points here.'
          : null;
    return {
      label: `Reset ${branch?.head ?? 'HEAD'} to this commit…`,
      ...(reason === null ? {} : { disabled: true, title: reason }),
      onSelect: () => {
        if (head !== null) {
          branchActions.reset(branch?.head ?? null, head, commitId, `commit ${short}`);
        }
      },
    };
  };
  const editAction = (commit: CommitSummary) => {
    const branch = summary.data?.branch.head ?? null;
    const reason =
      operations.blocker() ??
      (commit.parents.length > 1 ? 'The history can be edited only after the last merge.' : null);
    return {
      label: 'Edit commits from here…',
      ...(reason === null ? {} : { disabled: true, title: reason }),
      onSelect: () => {
        if (branch !== null) {
          historyEdit.open(branch, commit.id);
        }
      },
    };
  };
  const commitActions = (commit: CommitSummary) => {
    if (!writable) {
      return [];
    }
    const short = commit.id.slice(0, 7);
    return [
      {
        label: 'New branch here…',
        onSelect: () => {
          branchActions.create(commit.id, `commit ${short}`);
        },
      },
      {
        label: 'New tag here…',
        onSelect: () => {
          branchActions.createTag(commit.id, `commit ${short}`);
        },
      },
      {
        label: 'Check out this commit (no branch)',
        disabled: !hasWorkingTree,
        onSelect: () => {
          branchActions.detach(commit.id, short);
        },
      },
      ...operations.commitActions(commit, commit.id === summary.data?.branch.commit),
      resetAction(commit.id, short),
      editAction(commit),
      ...operations.menuActions(commit.id, `commit ${short}`, commit.id === summary.data?.branch.commit),
      ...(labels.get(commit.id) ?? [])
        .filter((label) => label.kind === 'tag')
        .map((label) => ({
          label: `Delete the tag ${label.text}…`,
          onSelect: () => {
            branchActions.deleteTag(label.text);
          },
        })),
    ];
  };

  const children = useMemo(() => {
    const byParent = new Map<string, string[]>();
    for (const commit of history.commits) {
      for (const parent of commit.parents) {
        byParent.set(parent, [...(byParent.get(parent) ?? []), commit.id]);
      }
    }
    return byParent;
  }, [history.commits]);
  const lanes = useMemo(
    () => Math.min(maxDrawnLanes, history.graph === null ? 0 : laneCount(history.graph)),
    [history.graph],
  );
  // Ages are relative to when the commits were loaded, so the rows stay the same while the list is open.
  const now = useMemo(() => new Date(history.updatedAt), [history.updatedAt]);
  const { loadMore } = history;
  const onLoadMore = useCallback(() => {
    void loadMore();
  }, [loadMore]);

  const changeFilters = useCallback(
    (next: HistoryFilters) => {
      setSearch((previous) => writeFilters(previous, next));
    },
    [setSearch],
  );

  const openedPath = selectedId === null ? null : search.get('file');

  const selectCommit = (id: string) => {
    setSearch(
      (previous) => {
        const next = new URLSearchParams(previous);
        next.set('commit', id);
        next.delete('file');
        return next;
      },
      { replace: true, flushSync: true },
    );
  };

  /** Shows the diff of a file of the selected commit (a new history entry when it opens), or closes it. */
  const openFile = (path: string | null) => {
    setSearch(
      (previous) => {
        const next = new URLSearchParams(previous);
        if (path === null) {
          next.delete('file');
        } else {
          next.set('file', path);
        }
        return next;
      },
      { replace: openedPath !== null && path !== null },
    );
  };

  const count = `${String(history.commits.length)}${history.hasMore ? '+' : ''}`;
  const commitsAndDetail = (
    <SplitPane
      storageKey="burl.history.detailWidth"
      defaultWidth={380}
      fixed="right"
      left={
        selectedId !== null && openedPath !== null ? (
          <CommitFileDiff
            repoId={repoId}
            commitId={selectedId}
            path={openedPath}
            onOpen={openFile}
            onClose={() => {
              openFile(null);
            }}
          />
        ) : (
          <>
            <PaneHeader title="History" detail={history.loaded ? count : undefined} />
            <FilterBar repoId={repoId} filters={filters} onChange={changeFilters} />
            {history.suggestCommitGraph && !hintDismissed && (
              <CommitGraphNotice
                onDismiss={() => {
                  setHintDismissed(true);
                }}
              />
            )}
            {history.error !== null && (
              <div className="p-pad">
                <ErrorMessage error={history.error} />
              </div>
            )}
            {history.loaded && history.commits.length === 0 && (
              <p className="p-pad text-muted">No commits match.</p>
            )}
            {branchActions.writes.failure !== null && (
              <DismissibleError
                error={branchActions.writes.failure}
                onDismiss={branchActions.writes.dismissFailure}
              />
            )}
            {operations.failure !== null && (
              <DismissibleError error={operations.failure} onDismiss={operations.dismissFailure} />
            )}
            {historyEdit.failure !== null && (
              <DismissibleError error={historyEdit.failure} onDismiss={historyEdit.dismissFailure} />
            )}
            {gitHub.failure !== null && (
              <DismissibleError error={gitHub.failure} onDismiss={gitHub.dismiss} />
            )}
            {branchActions.dialogs}
            {operations.dialogs}
            {historyEdit.dialogs}
            {history.commits.length > 0 && (
              <CommitList
                commitActions={commitActions}
                commitStatus={
                  gitHub.repository === null
                    ? undefined
                    : (commit) => {
                        const commitChecks = checks.get(commit.id);
                        return commitChecks === undefined ? null : (
                          <CheckStatus checks={commitChecks} onOpen={gitHub.openPage} />
                        );
                      }
                }
                onVisibleRange={onVisibleRange}
                ref={list}
                commits={history.commits}
                graph={history.graph}
                lanes={lanes}
                labels={labels}
                selectedId={selectedId}
                hasMore={history.hasMore}
                loadingMore={history.loadingMore}
                onLoadMore={onLoadMore}
                onSelect={(commit: CommitSummary) => {
                  selectCommit(commit.id);
                }}
                now={now}
              />
            )}
          </>
        )
      }
      right={
        selectedId === null ? (
          <RepositoryOverview
            repoId={repoId}
            showChanges={hasWorkingTree}
            hint={history.commits.length > 0 ? 'Select a commit to see its details.' : null}
          />
        ) : (
          <CommitDetail
            key={selectedId}
            repoId={repoId}
            commitId={selectedId}
            labels={labels.get(selectedId) ?? []}
            childIds={children.get(selectedId) ?? []}
            onSelectCommit={selectCommit}
            openedPath={openedPath}
            onOpenFile={openFile}
          />
        )
      }
    />
  );

  return (
    <SplitPane
      storageKey="burl.history.branchesWidth"
      defaultWidth={240}
      left={
        <BranchTree
          repoId={repoId}
          selection={filters.refs}
          onSelect={(refs) => {
            changeFilters({ ...filters, refs });
          }}
        />
      }
      right={commitsAndDetail}
    />
  );
}
