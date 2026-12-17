/** TanStack Query keys. Repository data is keyed under `['repo', repoId]` so one invalidation refreshes it all. */
export const queryKeys = {
  appInfo: ['app-info'] as const,
  settings: ['settings'] as const,
  repositories: ['repos'] as const,
  repository: (repoId: string) => ['repo', repoId] as const,
  summary: (repoId: string) => ['repo', repoId, 'summary'] as const,
  status: (repoId: string) => ['repo', repoId, 'status'] as const,
  encodings: ['encodings'] as const,
  file: (repoId: string, rev: string, path: string, full: boolean, encoding: string | null) =>
    ['repo', repoId, 'file', rev, path, full, encoding] as const,
  hunks: (
    repoId: string,
    from: string,
    to: string,
    path: string,
    oldPath: string | null,
    whitespace: string,
  ) => ['repo', repoId, 'hunks', from, to, path, oldPath, whitespace] as const,
  untracked: (repoId: string, dir: string) => ['repo', repoId, 'untracked', dir] as const,
  changedFiles: (repoId: string, from: string, to: string, paths: readonly string[]) =>
    ['repo', repoId, 'changed-files', from, to, paths] as const,
};
