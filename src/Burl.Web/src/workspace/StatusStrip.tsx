import { useNavigate } from 'react-router';
import type { RepositoryStatus } from '../api/repositories';
import { CheckMark } from '../github/CheckMark';
import { gitHubBranchName, useBranchPullRequest } from '../github/useBranchPullRequest';
import { useGitHub } from '../github/useGitHub';
import { useRepositoryAccess } from '../app/repositoryAccess';
import { useRepositoryStatus } from '../app/useRepositoryStatus';
import { useKeymap } from '../keyboard/useCommand';
import { pullRequestState } from '../pullRequests/labels';
import { BranchIcon } from '../ui/icons';
import { visibleText } from '../ui/visibleText';

const operationLabels: Record<NonNullable<RepositoryStatus['operation']>, string> = {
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

function headLabel(status: RepositoryStatus): string {
  const { branch } = status;
  if (branch.head !== null) {
    return visibleText(branch.head);
  }
  if (branch.commit === null) {
    return 'no commits yet';
  }
  return `detached at ${branch.commit.slice(0, 7)}`;
}

function changesLabel(status: RepositoryStatus): string {
  const { staged, unstaged, untracked, conflicted } = status.changes;
  const total = staged + unstaged + untracked + conflicted;
  return total === 0 ? 'clean' : `${String(total)} ${total === 1 ? 'change' : 'changes'}`;
}

/** The pull request of the current branch on GitHub, opening it in the Pull requests view. */
function BranchPullRequest({ repoId, status }: { repoId: string; status: RepositoryStatus }) {
  const navigate = useNavigate();
  const repository = useGitHub(repoId).repository;
  const branch =
    repository === null
      ? null
      : gitHubBranchName(status.branch.head, status.branch.upstream, repository.remote);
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
 * changes; `actions` on the right. Where the branch can be switched, its name is the button for it; where commits
 * can be pulled and pushed, those buttons show how many there are.
 */
export function StatusStrip({
  repoId,
  actions,
  onSwitchBranch,
}: {
  repoId: string;
  actions?: React.ReactNode;
  onSwitchBranch?: (() => void) | undefined;
}) {
  const keymap = useKeymap();
  const { writable } = useRepositoryAccess();
  const status = useRepositoryStatus(repoId);

  return (
    <div className="flex h-[34px] shrink-0 items-center gap-2 border-b border-border bg-panel px-pad text-small">
      {status.data === undefined ? (
        <span className="text-muted">{status.isError ? 'Status unavailable' : 'Loading…'}</span>
      ) : (
        <>
          {onSwitchBranch === undefined ? (
            <span className="font-semibold">{headLabel(status.data)}</span>
          ) : (
            <button
              type="button"
              aria-haspopup="dialog"
              title={keymap.describe('Switch to another branch', 'branch.switch')}
              className="flex h-6 min-w-0 items-center gap-1.5 rounded-ui border border-border bg-bg px-2 text-[14px] font-semibold hover:bg-hover"
              onClick={onSwitchBranch}
            >
              <BranchIcon size={14} />
              <span className="truncate">{headLabel(status.data)}</span>
              <span aria-hidden="true" className="text-muted">
                ▾
              </span>
            </button>
          )}
          {status.data.branch.upstream !== null && (
            <>
              {!writable && status.data.branch.ahead !== null && status.data.branch.behind !== null && (
                <Pill title="Commits ahead / behind the upstream">
                  ↑{status.data.branch.ahead} ↓{status.data.branch.behind}
                </Pill>
              )}
              <span className="text-muted">
                {status.data.branch.isUpstreamGone === true
                  ? `${visibleText(status.data.branch.upstream)} (gone)`
                  : `→ ${visibleText(status.data.branch.upstream)}`}
              </span>
            </>
          )}
          <BranchPullRequest repoId={repoId} status={status.data} />
          {status.data.operation !== null && <Pill>{operationLabels[status.data.operation]}</Pill>}
          <span
            className={`rounded-full px-2 leading-5 font-semibold ${changesLabel(status.data) === 'clean' ? 'text-status-ok' : 'bg-mod-bg text-text'}`}
          >
            {changesLabel(status.data) === 'clean' ? '✓ clean' : changesLabel(status.data)}
          </span>
        </>
      )}
      {actions}
    </div>
  );
}
