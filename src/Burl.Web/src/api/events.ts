import type { QueryKey } from '@tanstack/react-query';
import type { components } from './schema';

export type WatchFailure = components['schemas']['WatchFailureInfo'];

/** Change events of `GET /api/repos/{id}/events` (4.5). */
export const repositoryChangeEvents = ['status-changed', 'refs-changed', 'head-changed'] as const;
export type RepositoryChangeEvent = (typeof repositoryChangeEvents)[number];

/** Query kinds (the key segment after the repository id) that depend on the working tree and the index. */
const workingTreeKinds = new Set<unknown>([
  'operation',
  'status',
  'shared-index',
  'untracked',
  'tracked-files',
  'file',
  'hunks',
  'buffer-hunks',
  'changed-files',
]);

/** Whether a query of `repoId` is stale after `event`. Refs and HEAD change what every revision name resolves to. */
export function isStaleAfter(event: RepositoryChangeEvent, repoId: string, queryKey: QueryKey): boolean {
  if (queryKey[0] !== 'repo' || queryKey[1] !== repoId) {
    return false;
  }
  return event !== 'status-changed' || workingTreeKinds.has(queryKey[2]);
}

export function repositoryEventsUrl(repoId: string): string {
  return `/api/repos/${encodeURIComponent(repoId)}/events`;
}
