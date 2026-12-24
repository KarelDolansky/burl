import { useQuery } from '@tanstack/react-query';
import { useNavigate } from 'react-router';
import { fetchPullRequest, type PullRequestDetail, type PullRequestSummary } from '../api/github';
import { queryKeys } from '../api/queryKeys';
import { compareSearch } from '../compare/compareUrl';
import { CheckMark } from '../github/CheckMark';
import { gitHubQuery, hasRunningChecks } from '../github/gitHubQuery';
import { GitHubNotice } from '../github/GitHubNotice';
import { PaneHeader } from '../ui/PaneHeader';
import { pullRequestState, reviewDecisionLabel, reviewLabel } from './labels';

const buttonClass =
  'rounded-ui border border-border px-2 hover:bg-hover disabled:text-muted disabled:hover:bg-bg';

const intents: Record<PullRequestSummary['state'], string> = {
  Open: 'wants to merge',
  Closed: 'wanted to merge',
  Merged: 'got merged',
};

function compareHint(pullRequest: PullRequestSummary): string {
  if (pullRequest.comparable) {
    return 'Show the changes in the Compare view';
  }
  return pullRequest.fromFork
    ? 'The commits of the pull request are in a fork, which a fetch does not read'
    : 'The commits of the pull request are not in this repository; fetch first';
}

/**
 * The selected pull request: its branches, reviews and checks, with Compare and Open on GitHub. One that is not in the
 * list (`summary`), for example because it is merged, shows once its details are here.
 */
export function PullRequestDetailPane({
  repoId,
  number,
  summary,
  onOpenPage,
}: {
  repoId: string;
  number: number;
  summary: PullRequestSummary | null;
  onOpenPage: (url: string) => void;
}) {
  const navigate = useNavigate();
  const detail = useQuery({
    queryKey: queryKeys.gitHubPullRequest(repoId, number),
    queryFn: () => fetchPullRequest(repoId, number),
    ...gitHubQuery<PullRequestDetail>((data) => hasRunningChecks(data.pullRequest)),
  });
  const pullRequest = detail.data?.pullRequest ?? summary;
  if (pullRequest === null) {
    return (
      <section aria-label="Pull request" className="flex min-h-0 flex-1 flex-col bg-bg">
        <PaneHeader title={`#${String(number)}`} />
        {detail.error === null ? (
          <p className="p-pad text-muted">Loading…</p>
        ) : (
          <GitHubNotice error={detail.error} />
        )}
      </section>
    );
  }
  const decision = reviewDecisionLabel(pullRequest.reviewDecision);
  return (
    <section aria-label="Pull request" className="flex min-h-0 flex-1 flex-col bg-bg">
      <PaneHeader title={`#${String(pullRequest.number)}`} detail={pullRequestState(pullRequest)} />
      <div className="flex min-h-0 flex-1 flex-col gap-3 overflow-y-auto p-pad">
        <h2 className="text-base font-semibold">{pullRequest.title}</h2>
        <p className="text-muted">
          {pullRequest.author ?? 'A former user'} {intents[pullRequest.state]}{' '}
          <span className="font-mono text-text">{pullRequest.headBranch}</span>
          {pullRequest.fromFork ? ' from a fork' : ''} into{' '}
          <span className="font-mono text-text">{pullRequest.baseBranch}</span>
        </p>
        <div className="flex flex-wrap gap-2">
          <button
            type="button"
            className={buttonClass}
            disabled={!pullRequest.comparable}
            title={compareHint(pullRequest)}
            onClick={() => {
              const search = compareSearch({
                a: pullRequest.baseCommit,
                b: pullRequest.headCommit,
                mode: 'ThreeDot',
              });
              void navigate(`/repo/${repoId}/compare?${search.toString()}`);
            }}
          >
            Compare
          </button>
          <button
            type="button"
            className={buttonClass}
            onClick={() => {
              onOpenPage(pullRequest.url);
            }}
          >
            Open on GitHub
          </button>
        </div>
        {detail.error !== null && <GitHubNotice error={detail.error} />}
        <div className="flex flex-col gap-1">
          <h3 className="font-semibold">Reviews</h3>
          {decision !== null && <p>{decision}</p>}
          {detail.data !== undefined && detail.data.reviews.length === 0 && (
            <p className="text-muted">No reviews yet.</p>
          )}
          <ul className="flex flex-col">
            {detail.data?.reviews.map((review, index) => (
              <li key={`${review.author ?? ''}-${String(index)}`}>{reviewLabel(review)}</li>
            ))}
          </ul>
        </div>
        <div className="flex flex-col gap-1">
          <h3 className="font-semibold">Checks</h3>
          {detail.data !== undefined && detail.data.checks.length === 0 && (
            <p className="text-muted">No checks.</p>
          )}
          <ul aria-label="Checks" className="flex flex-col">
            {detail.data?.checks.map((check, index) => (
              <li key={`${check.name}-${String(index)}`} className="flex items-center gap-2">
                <CheckMark state={check.state} />
                {check.url === null ? (
                  <span className="truncate">{check.name}</span>
                ) : (
                  <button
                    type="button"
                    className="truncate text-accent underline"
                    title={`Open ${check.name} on GitHub`}
                    onClick={() => {
                      if (check.url !== null) {
                        onOpenPage(check.url);
                      }
                    }}
                  >
                    {check.name}
                  </button>
                )}
              </li>
            ))}
          </ul>
        </div>
      </div>
    </section>
  );
}
