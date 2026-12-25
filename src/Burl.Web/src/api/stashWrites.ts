import { api } from './client';
import { ensureOk, unwrap } from './problem';
import type { components } from './schema';

export type StashApplyResult = components['schemas']['StashApplyResult'];

/**
 * Saves the local changes, or with `paths` only those of these files and directories (their untracked files always
 * included), as a stash; false when there was nothing to stash.
 */
export async function pushStash(
  repoId: string,
  message: string,
  includeUntracked: boolean,
  paths: readonly string[] | null = null,
): Promise<boolean> {
  const response = unwrap(
    'POST /api/repos/{repoId}/stashes',
    await api.POST('/api/repos/{repoId}/stashes', {
      params: { path: { repoId } },
      body: { message, includeUntracked, paths: paths === null ? null : [...paths] },
    }),
  );
  return response.created;
}

/** Applies a stash (by its commit id), and drops it when `pop` is set and it applied without conflicts. */
export async function applyStash(
  repoId: string,
  commit: string,
  pop: boolean,
  restoreIndex: boolean,
): Promise<StashApplyResult> {
  return unwrap(
    'POST /api/repos/{repoId}/stashes/apply',
    await api.POST('/api/repos/{repoId}/stashes/apply', {
      params: { path: { repoId } },
      body: { commit, pop, restoreIndex },
    }),
  );
}

/** Adds the changes that git put aside for a merge and did not bring back (`leftStash` of the status) to the stashes. */
export async function keepLeftStash(repoId: string, commit: string): Promise<void> {
  ensureOk(
    'POST /api/repos/{repoId}/stashes/keep',
    await api.POST('/api/repos/{repoId}/stashes/keep', { params: { path: { repoId } }, body: { commit } }),
  );
}

export async function dropStash(repoId: string, commit: string): Promise<void> {
  ensureOk(
    'POST /api/repos/{repoId}/stashes/drop',
    await api.POST('/api/repos/{repoId}/stashes/drop', { params: { path: { repoId } }, body: { commit } }),
  );
}
