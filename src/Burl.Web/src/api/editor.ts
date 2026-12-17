import { api } from './client';
import { ensureOk, unwrap } from './problem';
import type { components } from './schema';

export type EditorInfo = components['schemas']['EditorInfo'];

export async function fetchEditor(): Promise<EditorInfo> {
  return unwrap('GET /api/editor', await api.GET('/api/editor'));
}

/** Opens a working-tree file at a 1-based line in the external editor (plan 4.11). */
export async function openInEditor(repoId: string, path: string, line: number): Promise<void> {
  ensureOk(
    'POST /api/repos/{repoId}/open-in-editor',
    await api.POST('/api/repos/{repoId}/open-in-editor', {
      params: { path: { repoId } },
      body: { path, line },
    }),
  );
}
