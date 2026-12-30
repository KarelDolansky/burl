import { api } from './client';
import { ensureOk, unwrap } from './problem';
import type { components } from './schema';

export type CommitDraft = components['schemas']['CommitDraft'];
export type Amendment = components['schemas']['CommitAmendment'];

/** The commit message being written in the working tree, as it was saved last, also before a restart. */
export async function fetchCommitDraft(repoId: string): Promise<CommitDraft> {
  return unwrap(
    'GET /api/repos/{repoId}/commit-draft',
    await api.GET('/api/repos/{repoId}/commit-draft', { params: { path: { repoId } } }),
  );
}

/** Saves the commit message being written for the next start; an empty one removes what is saved. */
export async function saveCommitDraft(repoId: string, draft: CommitDraft): Promise<void> {
  ensureOk(
    'PUT /api/repos/{repoId}/commit-draft',
    await api.PUT('/api/repos/{repoId}/commit-draft', { params: { path: { repoId } }, body: draft }),
  );
}
