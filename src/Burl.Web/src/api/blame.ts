import { api } from './client';
import { JsonArrayReader } from './jsonArrayReader';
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
  if (body === null) {
    throw new Error('GET /api/repos/{repoId}/blame answered without a body.');
  }
  const reader = new JsonArrayReader();
  const decoder = new TextDecoder();
  const stream = body.getReader();
  try {
    for (;;) {
      const { done, value } = await stream.read();
      if (done) {
        break;
      }
      const chunks = reader.push(decoder.decode(value, { stream: true })) as BlameChunk[];
      if (chunks.length > 0) {
        yield chunks;
      }
    }
    const rest = reader.push(decoder.decode()) as BlameChunk[];
    reader.end();
    if (rest.length > 0) {
      yield rest;
    }
  } finally {
    stream.releaseLock();
  }
}
