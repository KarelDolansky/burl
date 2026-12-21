import { api } from './client';
import { unwrap } from './problem';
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
