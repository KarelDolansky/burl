import { api } from './client';
import { ensureOk, unwrap } from './problem';
import type { components } from './schema';

export type RepositoryInfo = components['schemas']['RepositoryInfo'];
export type RepositoryStatus = components['schemas']['RepositoryStatus'];
export type StatusEntry = components['schemas']['StatusEntry'];
export type FileChange = components['schemas']['FileChange'];
export type BranchStatus = components['schemas']['BranchStatus'];
export type TrustInfo = components['schemas']['TrustInfo'];

export async function listRepositories(): Promise<RepositoryInfo[]> {
  return unwrap('GET /api/repos', await api.GET('/api/repos'));
}

export async function openRepository(path: string): Promise<RepositoryInfo> {
  return unwrap('POST /api/repos/open', await api.POST('/api/repos/open', { body: { path } }));
}

/** Puts the open repositories in the order of `repoIds`, which is that of the tabs. */
export async function orderRepositories(repoIds: string[]): Promise<void> {
  ensureOk('PUT /api/repos/order', await api.PUT('/api/repos/order', { body: { repoIds } }));
}

export async function closeRepository(repoId: string): Promise<void> {
  ensureOk(
    'DELETE /api/repos/{repoId}',
    await api.DELETE('/api/repos/{repoId}', { params: { path: { repoId } } }),
  );
}

export async function trustRepository(repoId: string): Promise<TrustInfo> {
  return unwrap(
    'PUT /api/repos/{repoId}/trust',
    await api.PUT('/api/repos/{repoId}/trust', { params: { path: { repoId } } }),
  );
}

export async function fetchStatus(repoId: string, signal: AbortSignal): Promise<RepositoryStatus> {
  return unwrap(
    'GET /api/repos/{repoId}/status',
    await api.GET('/api/repos/{repoId}/status', { params: { path: { repoId } }, signal }),
  );
}

export type FileContent = components['schemas']['FileContent'];
export type FileHunks = components['schemas']['FileHunks'];
export type Hunk = components['schemas']['Hunk'];
export type ModeChange = components['schemas']['ModeChange'];
export type LineEndingChange = components['schemas']['LineEndingChange'];
export type WhitespaceMode = components['schemas']['WhitespaceMode'];

/** `worktree`, `index` or a revision. */
export type Revision = string;

export async function fetchFile(
  repoId: string,
  rev: Revision,
  path: string,
  options: { full?: boolean; encoding?: string },
  signal: AbortSignal,
): Promise<FileContent> {
  return unwrap(
    'GET /api/repos/{repoId}/file',
    await api.GET('/api/repos/{repoId}/file', {
      params: { path: { repoId }, query: { rev, path, ...options } },
      signal,
    }),
  );
}

export async function fetchHunks(
  repoId: string,
  from: Revision,
  to: Revision,
  path: string,
  oldPath: string | null,
  whitespace: WhitespaceMode,
  full: boolean,
  signal: AbortSignal,
): Promise<FileHunks> {
  return unwrap(
    'GET /api/repos/{repoId}/diff/hunks',
    await api.GET('/api/repos/{repoId}/diff/hunks', {
      params: {
        path: { repoId },
        query: { from, to, path, whitespace, full, ...(oldPath === null ? {} : { oldPath }) },
      },
      signal,
    }),
  );
}

export async function fetchUntracked(repoId: string, dir: string, signal: AbortSignal): Promise<string[]> {
  return unwrap(
    'GET /api/repos/{repoId}/untracked',
    await api.GET('/api/repos/{repoId}/untracked', { params: { path: { repoId }, query: { dir } }, signal }),
  );
}

export type ChangedFile = components['schemas']['ChangedFile'];

/** Files that differ between two sides; untracked files are not included. */
export async function fetchChangedFiles(
  repoId: string,
  from: Revision,
  to: Revision,
  paths: readonly string[],
  signal: AbortSignal,
): Promise<ChangedFile[]> {
  return unwrap(
    'POST /api/repos/{repoId}/diff/files',
    await api.POST('/api/repos/{repoId}/diff/files', {
      params: { path: { repoId } },
      body: { from, to, paths: [...paths] },
      signal,
    }),
  );
}

export type FileSaveRequest = components['schemas']['FileSaveRequest'];
export type FileSaveResult = components['schemas']['FileSaveResult'];

/** Saves an edited working-tree file; 409 when it changed on disk since `baseHash`. */
export async function saveFile(
  repoId: string,
  path: string,
  request: FileSaveRequest,
): Promise<FileSaveResult> {
  return unwrap(
    'PUT /api/repos/{repoId}/file',
    await api.PUT('/api/repos/{repoId}/file', {
      params: { path: { repoId }, query: { path } },
      body: request,
    }),
  );
}

export type BufferHunksRequest = components['schemas']['BufferHunksRequest'];
export type TextHunksRequest = components['schemas']['TextHunksRequest'];

/** Hunks of an unsaved buffer against the index or a revision. */
export async function fetchBufferHunks(
  repoId: string,
  request: BufferHunksRequest,
  signal: AbortSignal,
): Promise<FileHunks> {
  return unwrap(
    'POST /api/repos/{repoId}/diff/hunks-for-buffer',
    await api.POST('/api/repos/{repoId}/diff/hunks-for-buffer', {
      params: { path: { repoId } },
      body: request,
      signal,
    }),
  );
}

/** Hunks between two unsaved texts (merging an edit with the file on disk). */
export async function fetchTextHunks(
  repoId: string,
  request: TextHunksRequest,
  signal: AbortSignal,
): Promise<FileHunks> {
  return unwrap(
    'POST /api/repos/{repoId}/diff/hunks-for-texts',
    await api.POST('/api/repos/{repoId}/diff/hunks-for-texts', {
      params: { path: { repoId } },
      body: request,
      signal,
    }),
  );
}
