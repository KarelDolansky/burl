import { api } from './client';
import { ensureOk, unwrap } from './problem';
import type { components } from './schema';

export type StashApplyResult = components['schemas']['StashApplyResult'];

/**
 * Saves the local changes, or with `paths` only those of these files and directories (their untracked files always
 * included), as a stash; false when there was nothing to stash. 409 `filtered-away` when the stash would bring files
 * back without what a filter leaves out, unless `evenIfFiltered`.
 */
export async function pushStash(
  repoId: string,
  message: string,
  includeUntracked: boolean,
  paths: readonly string[] | null,
  evenIfFiltered: boolean,
): Promise<boolean> {
  const response = unwrap(
    'POST /api/repos/{repoId}/stashes',
    await api.POST('/api/repos/{repoId}/stashes', {
      params: { path: { repoId } },
      body: { message, includeUntracked, paths: paths === null ? null : [...paths], evenIfFiltered },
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

/**
 * Adds changes that no list of git shows to the stashes: those that git put aside for a merge and did not bring back
 * (`leftStash` of the status), or a stash that is not listed any more.
 */
export async function keepStash(repoId: string, commit: string): Promise<void> {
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
