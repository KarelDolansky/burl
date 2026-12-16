import { api } from './client';
import { ensureOk, unwrap } from './problem';
import type { components } from './schema';

export type RepositoryInfo = components['schemas']['RepositoryInfo'];
export type RepositorySummary = components['schemas']['RepositorySummary'];
export type RepositoryStatus = components['schemas']['RepositoryStatus'];
export type StatusEntry = components['schemas']['StatusEntry'];
export type FileChange = components['schemas']['FileChange'];
export type BranchStatus = components['schemas']['BranchStatus'];

export async function listRepositories(): Promise<RepositoryInfo[]> {
  return unwrap('GET /api/repos', await api.GET('/api/repos'));
}

export async function openRepository(path: string): Promise<RepositoryInfo> {
  return unwrap('POST /api/repos/open', await api.POST('/api/repos/open', { body: { path } }));
}

export async function closeRepository(repoId: string): Promise<void> {
  ensureOk(
    'DELETE /api/repos/{repoId}',
    await api.DELETE('/api/repos/{repoId}', { params: { path: { repoId } } }),
  );
}

export async function fetchSummary(repoId: string): Promise<RepositorySummary> {
  return unwrap(
    'GET /api/repos/{repoId}/summary',
    await api.GET('/api/repos/{repoId}/summary', { params: { path: { repoId } } }),
  );
}

export async function fetchStatus(repoId: string): Promise<RepositoryStatus> {
  return unwrap(
    'GET /api/repos/{repoId}/status',
    await api.GET('/api/repos/{repoId}/status', { params: { path: { repoId } } }),
  );
}
