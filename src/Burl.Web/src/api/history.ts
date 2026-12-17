import { api } from './client';
import { unwrap } from './problem';
import type { components } from './schema';

export type GitRef = components['schemas']['GitRef'];
export type RefKind = components['schemas']['RefKind'];
export type CommitSummary = components['schemas']['CommitSummary'];
export type LogPage = components['schemas']['LogPage'];

export interface LogQuery {
  /** Where the history starts; HEAD when absent. */
  ref?: string;
  /** Only commits that change this path. */
  path?: string;
  skip?: number;
  take?: number;
}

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
