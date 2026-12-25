import { api } from './client';
import { readJsonArray } from './jsonArrayStream';
import { unwrap } from './problem';
import type { components } from './schema';

export type TreeListing = components['schemas']['TreeListing'];
export type TreeEntry = components['schemas']['TreeEntry'];
export type TreeEntryKind = components['schemas']['TreeEntryKind'];
export type FileRevision = components['schemas']['FileRevision'];

/** One directory at a revision (HEAD when `rev` is null); the top when `dir` is empty. */
export async function fetchTree(
  repoId: string,
  rev: string | null,
  dir: string,
  signal: AbortSignal,
): Promise<TreeListing> {
  return unwrap(
    'GET /api/repos/{repoId}/tree',
    await api.GET('/api/repos/{repoId}/tree', {
      params: {
        path: { repoId },
        query: { ...(rev === null ? {} : { rev }), ...(dir === '' ? {} : { path: dir }) },
      },
      signal,
    }),
  );
}

/**
 * A page of the commits that changed a file, in batches while the host streams them. Fewer than `take` mean the end of
 * the history. Problems found before the stream starts (revision, path) throw {@link ApiError}.
 */
export async function* streamFileHistory(
  repoId: string,
  rev: string,
  path: string,
  skip: number,
  take: number,
  signal: AbortSignal,
): AsyncGenerator<FileRevision[]> {
  const body = unwrap(
    'GET /api/repos/{repoId}/file-history',
    await api.GET('/api/repos/{repoId}/file-history', {
      params: { path: { repoId }, query: { rev, path, skip, take } },
      parseAs: 'stream',
      signal,
    }),
  );
  yield* readJsonArray<FileRevision>(body);
}

export type LineHistoryPage = components['schemas']['LineHistoryPage'];
export type LineRangeDiff = components['schemas']['LineRangeDiff'];
export type PatchHunk = components['schemas']['PatchHunk'];
export type PatchLine = components['schemas']['PatchLine'];

/** The commits that changed lines `start` to `end` of a file at a revision (`git log -L`). */
export async function fetchLineHistory(
  repoId: string,
  rev: string,
  path: string,
  start: number,
  end: number,
  skip: number,
  take: number,
  signal: AbortSignal,
): Promise<LineHistoryPage> {
  return unwrap(
    'GET /api/repos/{repoId}/line-history',
    await api.GET('/api/repos/{repoId}/line-history', {
      params: { path: { repoId }, query: { rev, path, start, end, skip, take } },
      signal,
    }),
  );
}

/** How one commit of a line history changed the range. */
export async function fetchLineDiff(
  repoId: string,
  rev: string,
  path: string,
  start: number,
  end: number,
  commit: string,
  signal: AbortSignal,
): Promise<LineRangeDiff> {
  return unwrap(
    'GET /api/repos/{repoId}/line-history/diff',
    await api.GET('/api/repos/{repoId}/line-history/diff', {
      params: { path: { repoId }, query: { rev, path, start, end, commit } },
      signal,
    }),
  );
}

/** All tracked paths in index order (`git ls-files`), for quick-open. */
export async function fetchTrackedFiles(repoId: string, signal: AbortSignal): Promise<string[]> {
  return unwrap(
    'GET /api/repos/{repoId}/files',
    await api.GET('/api/repos/{repoId}/files', { params: { path: { repoId } }, signal }),
  );
}
