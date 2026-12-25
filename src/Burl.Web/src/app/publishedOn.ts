import { ApiError } from '../api/problem';

/** A remote branch that has commits which a write would take off the local branch. */
export interface PublishedOn {
  remoteBranch: string;
  /** git cannot read the remote branch, so it is not known whether it has them. */
  isUnreadable: boolean;
}

/** The remote branch of a 409 `commit-published`, for the user to confirm the write; null for another failure. */
export function publishedOn(error: unknown): PublishedOn | null {
  if (!(error instanceof ApiError) || error.kind !== 'commit-published') {
    return null;
  }
  return {
    remoteBranch: error.problem?.remoteBranch ?? 'a remote branch',
    isUnreadable: error.problem?.isUnreadable ?? false,
  };
}
