import { api } from './client';
import { unwrap } from './problem';
import type { components, operations } from './schema';

export type GitRef = components['schemas']['GitRef'];
export type RefList = components['schemas']['RefList'];
export type UnreadableRef = components['schemas']['UnreadableRef'];
export type RefTip = components['schemas']['RefTip'];
export type RefKind = components['schemas']['RefKind'];
export type CommitSummary = components['schemas']['CommitSummary'];
export type LogPage = components['schemas']['LogPage'];
export type CommitDetail = components['schemas']['CommitDetail'];
export type CommitFileChange = components['schemas']['CommitFileChange'];
export type CommitSignature = components['schemas']['CommitSignature'];
export type Authors = components['schemas']['Authors'];
export type UpstreamTracking = components['schemas']['UpstreamTracking'];
export type Author = components['schemas']['Author'];

/** Which commits a history page lists; filters combine with AND, several values of one filter with OR. */
export type LogQuery = NonNullable<operations['GetLog']['parameters']['query']>;

export async function fetchRefs(repoId: string, signal: AbortSignal): Promise<RefList> {
  return unwrap(
    'GET /api/repos/{repoId}/refs',
    await api.GET('/api/repos/{repoId}/refs', { params: { path: { repoId } }, signal }),
  );
}

export async function fetchLog(
  repoId: string,
  query: LogQuery,
  signal: AbortSignal | null = null,
): Promise<LogPage> {
  return unwrap(
    'GET /api/repos/{repoId}/log',
    await api.GET('/api/repos/{repoId}/log', { params: { path: { repoId }, query }, signal }),
  );
}

export async function fetchCommit(
  repoId: string,
  revision: string,
  signal: AbortSignal,
): Promise<CommitDetail> {
  return unwrap(
    'GET /api/repos/{repoId}/commit/{revision}',
    await api.GET('/api/repos/{repoId}/commit/{revision}', {
      params: { path: { repoId, revision } },
      signal,
    }),
  );
}

export async function fetchAuthors(repoId: string, signal: AbortSignal): Promise<Authors> {
  return unwrap(
    'GET /api/repos/{repoId}/authors',
    await api.GET('/api/repos/{repoId}/authors', { params: { path: { repoId } }, signal }),
  );
}

/** Ahead/behind of local branches (full names) against their upstreams; branches without one are left out. */
export async function fetchTracking(
  repoId: string,
  branches: readonly string[],
  signal: AbortSignal,
): Promise<UpstreamTracking[]> {
  return unwrap(
    'POST /api/repos/{repoId}/refs/tracking',
    await api.POST('/api/repos/{repoId}/refs/tracking', {
      params: { path: { repoId } },
      body: { refs: [...branches] },
      signal,
    }),
  );
}

export async function fetchFavourites(repoId: string, signal: AbortSignal): Promise<string[]> {
  return unwrap(
    'GET /api/repos/{repoId}/favourites',
    await api.GET('/api/repos/{repoId}/favourites', { params: { path: { repoId } }, signal }),
  );
}

export async function saveFavourites(repoId: string, refs: readonly string[]): Promise<string[]> {
  return unwrap(
    'PUT /api/repos/{repoId}/favourites',
    await api.PUT('/api/repos/{repoId}/favourites', {
      params: { path: { repoId } },
      body: { refs: [...refs] },
    }),
  );
}
