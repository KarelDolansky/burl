import { api } from './client';
import { unwrap } from './problem';
import type { components, operations } from './schema';

export type GitRef = components['schemas']['GitRef'];
export type RefKind = components['schemas']['RefKind'];
export type CommitSummary = components['schemas']['CommitSummary'];
export type LogPage = components['schemas']['LogPage'];
export type CommitDetail = components['schemas']['CommitDetail'];
export type CommitFileChange = components['schemas']['CommitFileChange'];
export type CommitSignature = components['schemas']['CommitSignature'];
export type Authors = components['schemas']['Authors'];
export type UpstreamTracking = components['schemas']['UpstreamTracking'];

/** Which commits a history page lists; filters combine with AND, several values of one filter with OR. */
export type LogQuery = NonNullable<operations['GetLog']['parameters']['query']>;

export async function fetchRefs(repoId: string): Promise<GitRef[]> {
  return unwrap(
    'GET /api/repos/{repoId}/refs',
    await api.GET('/api/repos/{repoId}/refs', { params: { path: { repoId } } }),
  );
}

export async function fetchLog(repoId: string, query: LogQuery): Promise<LogPage> {
  return unwrap(
    'GET /api/repos/{repoId}/log',
    await api.GET('/api/repos/{repoId}/log', { params: { path: { repoId }, query } }),
  );
}

export async function fetchCommit(repoId: string, revision: string): Promise<CommitDetail> {
  return unwrap(
    'GET /api/repos/{repoId}/commit/{revision}',
    await api.GET('/api/repos/{repoId}/commit/{revision}', { params: { path: { repoId, revision } } }),
  );
}

export async function fetchAuthors(repoId: string): Promise<Authors> {
  return unwrap(
    'GET /api/repos/{repoId}/authors',
    await api.GET('/api/repos/{repoId}/authors', { params: { path: { repoId } } }),
  );
}
