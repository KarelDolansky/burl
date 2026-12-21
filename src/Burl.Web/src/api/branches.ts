import { api } from './client';
import { ensureOk, unwrap } from './problem';
import type { components } from './schema';

export type StashEntry = components['schemas']['StashEntry'];
export type Worktree = components['schemas']['Worktree'];
export type Submodule = components['schemas']['Submodule'];
export type Comparison = components['schemas']['Comparison'];
export type CompareMode = components['schemas']['CompareMode'];

export async function fetchStashes(repoId: string): Promise<StashEntry[]> {
  return unwrap(
    'GET /api/repos/{repoId}/stashes',
    await api.GET('/api/repos/{repoId}/stashes', { params: { path: { repoId } } }),
  );
}

export async function fetchWorktrees(repoId: string): Promise<Worktree[]> {
  return unwrap(
    'GET /api/repos/{repoId}/worktrees',
    await api.GET('/api/repos/{repoId}/worktrees', { params: { path: { repoId } } }),
  );
}

export async function fetchSubmodules(repoId: string): Promise<Submodule[]> {
  return unwrap(
    'GET /api/repos/{repoId}/submodules',
    await api.GET('/api/repos/{repoId}/submodules', { params: { path: { repoId } } }),
  );
}

export async function fetchComparison(
  repoId: string,
  a: string,
  b: string,
  mode: CompareMode,
): Promise<Comparison> {
  return unwrap(
    'GET /api/repos/{repoId}/compare',
    await api.GET('/api/repos/{repoId}/compare', { params: { path: { repoId }, query: { a, b, mode } } }),
  );
}

/** Switches the working tree to a local branch; 422 `git-refused` when local changes would be overwritten. */
export async function switchBranch(repoId: string, branch: string): Promise<void> {
  ensureOk(
    'POST /api/repos/{repoId}/branches/switch',
    await api.POST('/api/repos/{repoId}/branches/switch', { params: { path: { repoId } }, body: { branch } }),
  );
}

/** Checks out a commit without a branch. */
export async function detachHead(repoId: string, commit: string): Promise<void> {
  ensureOk(
    'POST /api/repos/{repoId}/detach',
    await api.POST('/api/repos/{repoId}/detach', { params: { path: { repoId } }, body: { commit } }),
  );
}

/** Creates a local branch at a commit id or full ref name; one created from `refs/remotes/…` tracks it. */
export async function createBranch(
  repoId: string,
  name: string,
  startPoint: string,
  switchTo: boolean,
): Promise<void> {
  ensureOk(
    'POST /api/repos/{repoId}/branches',
    await api.POST('/api/repos/{repoId}/branches', {
      params: { path: { repoId } },
      body: { name, startPoint, switchTo },
    }),
  );
}

/** Deletes a local branch; 409 `branch-not-merged` unless `force`. */
export async function deleteBranch(repoId: string, branch: string, force: boolean): Promise<void> {
  ensureOk(
    'POST /api/repos/{repoId}/branches/delete',
    await api.POST('/api/repos/{repoId}/branches/delete', {
      params: { path: { repoId } },
      body: { branch, force },
    }),
  );
}

export async function renameBranch(repoId: string, branch: string, newName: string): Promise<void> {
  ensureOk(
    'POST /api/repos/{repoId}/branches/rename',
    await api.POST('/api/repos/{repoId}/branches/rename', {
      params: { path: { repoId } },
      body: { branch, newName },
    }),
  );
}
