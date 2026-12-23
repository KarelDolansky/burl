import { api } from './client';
import { ensureOk, unwrap } from './problem';
import type { components } from './schema';

export type OperationDetails = components['schemas']['OperationDetails'];
export type OperationOutcome = components['schemas']['OperationOutcome'];
export type ConflictSide = components['schemas']['ConflictSide'];

export async function fetchOperation(repoId: string): Promise<OperationDetails> {
  return unwrap(
    'GET /api/repos/{repoId}/operation',
    await api.GET('/api/repos/{repoId}/operation', { params: { path: { repoId } } }),
  );
}

/** Merges `revision` (a commit id or full ref name) into the current branch. */
export async function merge(repoId: string, revision: string): Promise<OperationOutcome> {
  return unwrap(
    'POST /api/repos/{repoId}/merge',
    await api.POST('/api/repos/{repoId}/merge', { params: { path: { repoId } }, body: { revision } }),
  );
}

/** Rebases the current branch onto `revision` (a commit id or full ref name). */
export async function rebase(repoId: string, revision: string): Promise<OperationOutcome> {
  return unwrap(
    'POST /api/repos/{repoId}/rebase',
    await api.POST('/api/repos/{repoId}/rebase', { params: { path: { repoId } }, body: { revision } }),
  );
}

/** Applies `commit` on top of the current branch; 409 `nothing-to-apply` when the branch has its changes already. */
export async function cherryPick(repoId: string, commit: string): Promise<OperationOutcome> {
  return unwrap(
    'POST /api/repos/{repoId}/cherry-pick',
    await api.POST('/api/repos/{repoId}/cherry-pick', {
      params: { path: { repoId } },
      body: { revision: commit },
    }),
  );
}

/** Adds a commit that takes the changes of `commit` back; 409 `nothing-to-apply` when they are gone already. */
export async function revertCommit(repoId: string, commit: string): Promise<OperationOutcome> {
  return unwrap(
    'POST /api/repos/{repoId}/revert',
    await api.POST('/api/repos/{repoId}/revert', {
      params: { path: { repoId } },
      body: { revision: commit },
    }),
  );
}

export async function continueRebase(repoId: string): Promise<OperationOutcome> {
  return unwrap(
    'POST /api/repos/{repoId}/rebase/continue',
    await api.POST('/api/repos/{repoId}/rebase/continue', { params: { path: { repoId } } }),
  );
}

export async function skipRebaseCommit(repoId: string): Promise<OperationOutcome> {
  return unwrap(
    'POST /api/repos/{repoId}/rebase/skip',
    await api.POST('/api/repos/{repoId}/rebase/skip', { params: { path: { repoId } } }),
  );
}

export async function abortOperation(repoId: string): Promise<void> {
  ensureOk(
    'POST /api/repos/{repoId}/operation/abort',
    await api.POST('/api/repos/{repoId}/operation/abort', { params: { path: { repoId } } }),
  );
}

/** Replaces conflicted files with HEAD's or the incoming version; they stay conflicted until staged. */
export async function takeConflictSide(
  repoId: string,
  paths: readonly string[],
  side: ConflictSide,
): Promise<void> {
  ensureOk(
    'POST /api/repos/{repoId}/conflicts/take',
    await api.POST('/api/repos/{repoId}/conflicts/take', {
      params: { path: { repoId } },
      body: { paths: [...paths], side },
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
