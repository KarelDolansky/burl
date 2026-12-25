import { api } from './client';
import { readJsonArray } from './jsonArrayStream';
import { unwrap } from './problem';
import type { components } from './schema';

export type BlameChunk = components['schemas']['BlameChunk'];
export type BlameCommit = components['schemas']['BlameCommit'];

/**
 * The chunks of `path` at `rev` while the host streams them, in batches as they arrive. Problems found before the
 * stream starts (revision, path) throw {@link ApiError}.
 */
export async function* streamBlame(
  repoId: string,
  rev: string,
  path: string,
  signal: AbortSignal,
): AsyncGenerator<BlameChunk[]> {
  const body = unwrap(
    'GET /api/repos/{repoId}/blame',
    await api.GET('/api/repos/{repoId}/blame', {
      params: { path: { repoId }, query: { rev, path } },
      parseAs: 'stream',
      signal,
    }),
  );
  yield* readJsonArray<BlameChunk>(body);
}
