import type { QueryClient } from '@tanstack/react-query';

const repositories = new WeakMap<QueryClient, Set<string>>();

/** Says whether something in a repository can change without an event: on a server, on a network share, or unwatched. */
export function setUnreportedChanges(queryClient: QueryClient, repoId: string, unreported: boolean): void {
  let known = repositories.get(queryClient);
  if (known === undefined) {
    known = new Set();
    repositories.set(queryClient, known);
  }
  if (unreported) {
    known.add(repoId);
  } else {
    known.delete(repoId);
  }
}

export function hasUnreportedChanges(queryClient: QueryClient, repoId: string): boolean {
  return repositories.get(queryClient)?.has(repoId) ?? false;
}
