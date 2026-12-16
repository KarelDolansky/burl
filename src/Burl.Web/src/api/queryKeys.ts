/** TanStack Query keys. Repository data is keyed under `['repo', repoId]` so one invalidation refreshes it all. */
export const queryKeys = {
  appInfo: ['app-info'] as const,
  settings: ['settings'] as const,
  repositories: ['repos'] as const,
  repository: (repoId: string) => ['repo', repoId] as const,
  summary: (repoId: string) => ['repo', repoId, 'summary'] as const,
  status: (repoId: string) => ['repo', repoId, 'status'] as const,
};
