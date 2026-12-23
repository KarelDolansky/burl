import { api } from './client';
import { ensureOk, unwrap } from './problem';
import type { components } from './schema';

export type SharedIndexInfo = components['schemas']['SharedIndexInfo'];

/** Whether to offer `core.checkStat=minimal`, because git of another system uses the repository too. */
export async function fetchSharedIndex(repoId: string, signal: AbortSignal): Promise<SharedIndexInfo> {
  return unwrap(
    'GET /api/repos/{repoId}/shared-index',
    await api.GET('/api/repos/{repoId}/shared-index', { params: { path: { repoId } }, signal }),
  );
}

/** Sets `core.checkStat=minimal` in the repository's config. */
export async function setMinimalCheck(repoId: string): Promise<void> {
  ensureOk(
    'POST /api/repos/{repoId}/shared-index/minimal-check',
    await api.POST('/api/repos/{repoId}/shared-index/minimal-check', { params: { path: { repoId } } }),
  );
}

/** Does not offer it for the repository again. */
export async function declineMinimalCheck(repoId: string): Promise<void> {
  ensureOk(
    'POST /api/repos/{repoId}/shared-index/declined',
    await api.POST('/api/repos/{repoId}/shared-index/declined', { params: { path: { repoId } } }),
  );
}
