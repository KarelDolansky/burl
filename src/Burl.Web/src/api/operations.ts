import type { DiscardResult } from './changes';
import { api } from './client';
import { ensureOk, unwrap } from './problem';
import type { components } from './schema';

export type OperationDetails = components['schemas']['OperationDetails'];
export type OperationOutcome = components['schemas']['OperationOutcome'];
export type ConflictSide = components['schemas']['ConflictSide'];
export type EditableCommit = components['schemas']['EditableCommit'];
export type EditableHistory = components['schemas']['EditableHistory'];
export type HistoryEditAction = components['schemas']['HistoryEditAction'];
export type HistoryEditStep = components['schemas']['HistoryEditStep'];

export async function fetchOperation(repoId: string, signal: AbortSignal): Promise<OperationDetails> {
  return unwrap(
    'GET /api/repos/{repoId}/operation',
    await api.GET('/api/repos/{repoId}/operation', { params: { path: { repoId } }, signal }),
  );
}

/**
 * Merges `revision` (a commit id or full ref name) into `branch`. This and the other operations are 409
 * `branch-changed` when `branch` is not the current one any more.
 */
export async function merge(repoId: string, branch: string, revision: string): Promise<OperationOutcome> {
  return unwrap(
    'POST /api/repos/{repoId}/merge',
    await api.POST('/api/repos/{repoId}/merge', { params: { path: { repoId } }, body: { branch, revision } }),
  );
}

/** Rebases `branch`, the current one, onto `revision` (a commit id or full ref name). */
export async function rebase(repoId: string, branch: string, revision: string): Promise<OperationOutcome> {
  return unwrap(
    'POST /api/repos/{repoId}/rebase',
    await api.POST('/api/repos/{repoId}/rebase', {
      params: { path: { repoId } },
      body: { branch, revision },
    }),
  );
}

/** Applies `commit` on top of `branch`, the current one; 409 `nothing-to-apply` when the branch has its changes already. */
export async function cherryPick(repoId: string, branch: string, commit: string): Promise<OperationOutcome> {
  return unwrap(
    'POST /api/repos/{repoId}/cherry-pick',
    await api.POST('/api/repos/{repoId}/cherry-pick', {
      params: { path: { repoId } },
      body: { branch, revision: commit },
    }),
  );
}

/** Adds a commit to `branch`, the current one, that takes the changes of `commit` back; 409 `nothing-to-apply` when they are gone already. */
export async function revertCommit(
  repoId: string,
  branch: string,
  commit: string,
): Promise<OperationOutcome> {
  return unwrap(
    'POST /api/repos/{repoId}/revert',
    await api.POST('/api/repos/{repoId}/revert', {
      params: { path: { repoId } },
      body: { branch, revision: commit },
    }),
  );
}

/** The operations Burl starts, concludes and aborts. */
export type OperationKind = 'Merge' | 'Rebase' | 'CherryPick' | 'Revert';

/** Any operation that git waits in, also one that Burl does not run, such as a bisect. */
export type OperationInProgress = NonNullable<components['schemas']['OperationInProgress']>;

/** The operation in progress as the user saw it when they asked for one of its steps, or for a commit during it. */
export interface SeenOperation<T extends OperationInProgress = OperationKind> {
  operation: T;
  /** The merged commit, or the one it stopped at; null when none was shown. */
  stoppedAt: string | null;
}

/**
 * Continues a rebase, or a cherry-pick or revert of several commits once the one it stopped at is committed; 409
 * `operation-moved-on` when it is at another commit than `seen`, or another operation is in progress.
 */
export async function continueOperation(repoId: string, seen: SeenOperation): Promise<OperationOutcome> {
  return unwrap(
    'POST /api/repos/{repoId}/operation/continue',
    await api.POST('/api/repos/{repoId}/operation/continue', {
      params: { path: { repoId } },
      body: seen,
    }),
  );
}

/**
 * Leaves out the commit the operation stopped at; 409 `operation-moved-on` like {@link continueOperation}. The files it
 * replaces are copied first unless `withoutBackup` (413 when they are too large).
 */
export async function skipCommit(
  repoId: string,
  seen: SeenOperation,
  withoutBackup: boolean,
): Promise<OperationOutcome> {
  return unwrap(
    'POST /api/repos/{repoId}/operation/skip',
    await api.POST('/api/repos/{repoId}/operation/skip', {
      params: { path: { repoId } },
      body: { ...seen, withoutBackup },
    }),
  );
}

/** Aborts the operation; 409 `operation-moved-on` like {@link continueOperation}, and files are copied like {@link skipCommit}. */
export async function abortOperation(
  repoId: string,
  seen: SeenOperation,
  withoutBackup: boolean,
): Promise<void> {
  ensureOk(
    'POST /api/repos/{repoId}/operation/abort',
    await api.POST('/api/repos/{repoId}/operation/abort', {
      params: { path: { repoId } },
      body: { ...seen, withoutBackup },
    }),
  );
}

/**
 * Replaces conflicted files with HEAD's or the incoming version; they stay conflicted until staged. The files are copied
 * first unless `withoutBackup` (413 when they are too large).
 */
export async function takeConflictSide(
  repoId: string,
  paths: readonly string[],
  side: ConflictSide,
  withoutBackup: boolean,
): Promise<DiscardResult> {
  return unwrap(
    'POST /api/repos/{repoId}/conflicts/take',
    await api.POST('/api/repos/{repoId}/conflicts/take', {
      params: { path: { repoId } },
      body: { paths: [...paths], side, withoutBackup },
    }),
  );
}

/** The given conflicted paths whose file still has conflict markers. */
export async function pathsWithConflictMarkers(repoId: string, paths: readonly string[]): Promise<string[]> {
  const response = unwrap(
    'POST /api/repos/{repoId}/conflicts/markers',
    await api.POST('/api/repos/{repoId}/conflicts/markers', {
      params: { path: { repoId } },
      body: { paths: [...paths] },
    }),
  );
  return response.paths;
}

/** The commits from HEAD back to `from`, newest first with their messages; 422 `history-not-editable` with a merge on the way. */
export async function fetchEditableHistory(repoId: string, from: string): Promise<EditableHistory> {
  return unwrap(
    'GET /api/repos/{repoId}/history-edit',
    await api.GET('/api/repos/{repoId}/history-edit', { params: { path: { repoId }, query: { from } } }),
  );
}

/**
 * Rewrites the last commits of `branch`, the current one as the user saw it; `steps` are oldest first. 409 `branch-changed`
 * when another branch is checked out, 409 `commit-published` unless `evenIfPublished`.
 */
export async function editHistory(
  repoId: string,
  branch: string | null,
  head: string,
  steps: HistoryEditStep[],
  evenIfPublished: boolean,
): Promise<OperationOutcome> {
  return unwrap(
    'POST /api/repos/{repoId}/history-edit',
    await api.POST('/api/repos/{repoId}/history-edit', {
      params: { path: { repoId } },
      body: { branch, head, steps, evenIfPublished },
    }),
  );
}
