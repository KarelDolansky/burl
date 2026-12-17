import { api } from './client';
import { unwrap } from './problem';
import type { components } from './schema';

export type TreeListing = components['schemas']['TreeListing'];
export type TreeEntry = components['schemas']['TreeEntry'];
export type TreeEntryKind = components['schemas']['TreeEntryKind'];
export type FileHistoryPage = components['schemas']['FileHistoryPage'];
export type FileRevision = components['schemas']['FileRevision'];

/** One directory at a revision (HEAD when `rev` is null); the top when `dir` is empty. */
export async function fetchTree(repoId: string, rev: string | null, dir: string): Promise<TreeListing> {
  return unwrap(
    'GET /api/repos/{repoId}/tree',
    await api.GET('/api/repos/{repoId}/tree', {
      params: {
        path: { repoId },
        query: { ...(rev === null ? {} : { rev }), ...(dir === '' ? {} : { path: dir }) },
      },
    }),
  );
}

export async function fetchFileHistory(
  repoId: string,
  rev: string,
  path: string,
  skip: number,
  take: number,
): Promise<FileHistoryPage> {
  return unwrap(
    'GET /api/repos/{repoId}/file-history',
    await api.GET('/api/repos/{repoId}/file-history', {
      params: { path: { repoId }, query: { rev, path, skip, take } },
    }),
  );
}
