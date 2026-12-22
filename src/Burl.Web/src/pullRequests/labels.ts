import type { PullRequestDetail, PullRequestSummary } from '../api/github';

type Review = PullRequestDetail['reviews'][number];

/** Open, draft, merged or closed. */
export function pullRequestState(pullRequest: PullRequestSummary): string {
  if (pullRequest.state === 'Open') {
    return pullRequest.isDraft ? 'Draft' : 'Open';
  }
  return pullRequest.state === 'Merged' ? 'Merged' : 'Closed';
}

const decisions: Record<NonNullable<PullRequestSummary['reviewDecision']>, string> = {
  Approved: 'Approved',
  ChangesRequested: 'Changes requested',
  ReviewRequired: 'Review required',
};

export function reviewDecisionLabel(decision: PullRequestSummary['reviewDecision']): string | null {
  return decision === null ? null : decisions[decision];
}

const reviewStates: Record<Review['state'], string> = {
  Approved: 'approved',
  ChangesRequested: 'requested changes',
  Commented: 'commented',
  Dismissed: 'review dismissed',
};

/** "alice-example approved"; a deleted account is "A former user". */
export function reviewLabel(review: Review): string {
  return `${review.author ?? 'A former user'} ${reviewStates[review.state]}`;
}
