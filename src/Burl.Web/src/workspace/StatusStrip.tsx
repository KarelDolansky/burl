import { useQuery } from '@tanstack/react-query';
import { useNavigate } from 'react-router';
import { queryKeys } from '../api/queryKeys';
import { fetchSummary, type RepositorySummary } from '../api/repositories';
import { CheckMark } from '../github/CheckMark';
import { gitHubBranchName, useBranchPullRequest } from '../github/useBranchPullRequest';
import { useGitHub } from '../github/useGitHub';
import { pullRequestState } from '../pullRequests/labels';

const operationLabels: Record<NonNullable<RepositorySummary['operation']>, string> = {
  Merge: 'merging',
  Rebase: 'rebasing',
  ApplyMailbox: 'applying patches',
  CherryPick: 'cherry-picking',
  Revert: 'reverting',
  Bisect: 'bisecting',
};

function Pill({ children, title }: { children: React.ReactNode; title?: string }) {
  return (
    <span title={title} className="rounded-full border border-border bg-panel-2 px-2 leading-4">
      {children}
    </span>
  );
}

function headLabel(summary: RepositorySummary): string {
  const { branch } = summary;
  if (branch.head !== null) {
    return branch.head;
  }
  if (branch.commit === null) {
    return 'no commits yet';
  }
  return `detached at ${branch.commit.slice(0, 7)}`;
}

function changesLabel(summary: RepositorySummary): string {
  const { staged, unstaged, untracked, conflicted } = summary.changes;
  const total = staged + unstaged + untracked + conflicted;
  return total === 0 ? 'clean' : `${String(total)} ${total === 1 ? 'change' : 'changes'}`;
}

/** The pull request of the current branch on GitHub, opening it in the Pull requests view. */
function BranchPullRequest({ repoId, summary }: { repoId: string; summary: RepositorySummary }) {
  const navigate = useNavigate();
  const repository = useGitHub(repoId).repository;
  const branch =
    repository === null
      ? null
      : gitHubBranchName(summary.branch.head, summary.branch.upstream, repository.remote);
  const pullRequest = useBranchPullRequest(repoId, branch);
  if (pullRequest === null) {
    return null;
  }
  const state = pullRequestState(pullRequest);
  return (
    <button
      type="button"
      title={`Pull request #${String(pullRequest.number)}: ${pullRequest.title} (${state.toLowerCase()})`}
      className="flex items-center gap-1 rounded-full border border-border bg-panel-2 px-2 leading-4 hover:bg-hover"
      onClick={() => {
        void navigate(`/repo/${repoId}/pull-requests?number=${String(pullRequest.number)}`);
      }}
    >
      #{pullRequest.number} {state.toLowerCase()}
      {pullRequest.checks !== null && <CheckMark state={pullRequest.checks} />}
    </button>
  );
}

/**
 * Branch, upstream with ahead/behind, the branch's pull request on GitHub, operation in progress and the number of
 * changes; `actions` on the right.
 */
export function StatusStrip({ repoId, actions }: { repoId: string; actions?: React.ReactNode }) {
  const summary = useQuery({ queryKey: queryKeys.summary(repoId), queryFn: () => fetchSummary(repoId) });

  return (
    <div className="flex h-[26px] shrink-0 items-center gap-2 border-b border-border bg-panel px-pad text-small">
      {summary.data === undefined ? (
        <span className="text-muted">{summary.isError ? 'Status unavailable' : 'Loading…'}</span>
      ) : (
        <>
          <span className="font-semibold">{headLabel(summary.data)}</span>
          {summary.data.branch.upstream !== null && (
            <>
              {summary.data.branch.ahead !== null && summary.data.branch.behind !== null && (
                <Pill title="Commits ahead / behind the upstream">
                  ↑{summary.data.branch.ahead} ↓{summary.data.branch.behind}
                </Pill>
              )}
              <span className="text-muted">
                · {summary.data.branch.upstream}
                {summary.data.branch.isUpstreamGone === true ? ' (gone)' : ''}
              </span>
            </>
          )}
          <BranchPullRequest repoId={repoId} summary={summary.data} />
          {summary.data.operation !== null && <Pill>{operationLabels[summary.data.operation]}</Pill>}
          <span className="text-muted">· {changesLabel(summary.data)}</span>
        </>
      )}
      {actions}
    </div>
  );
}
