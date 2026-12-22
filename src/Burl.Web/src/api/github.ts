import { api } from './client';
import { ensureOk, unwrap } from './problem';
import type { components } from './schema';

export type GitHubRepository = components['schemas']['GitHubRepositoryInfo'];

/** The repository on github.com a remote points to; null when none does. */
export async function fetchGitHubRepository(repoId: string): Promise<GitHubRepository | null> {
  const response = unwrap(
    'GET /api/repos/{repoId}/github',
    await api.GET('/api/repos/{repoId}/github', { params: { path: { repoId } } }),
  );
  return response.repository;
}

/** Opens an https page on github.com in the default browser. */
export async function openWebPage(url: string): Promise<void> {
  ensureOk('POST /api/app/open-web-page', await api.POST('/api/app/open-web-page', { body: { url } }));
}
