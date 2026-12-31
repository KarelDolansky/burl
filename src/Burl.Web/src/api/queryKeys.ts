import type { CompareMode } from './branches';
import type { LogQuery } from './history';
import type { WhitespaceMode } from './repositories';

/** TanStack Query keys. Repository data is keyed under `['repo', repoId]` so one invalidation refreshes it all. */
export const queryKeys = {
  appInfo: ['app-info'] as const,
  settings: ['settings'] as const,
  editor: ['editor'] as const,
  previousTabs: ['previous-tabs'] as const,
  update: ['update'] as const,
  damagedFiles: ['damaged-files'] as const,
  /** What an inspection found, kept apart from `['repo', repoId]`: a repair is about the list that the user saw. */
  damage: (repoId: string) => ['damage', repoId] as const,
  repositoryCheck: (repoId: string) => ['repository-check', repoId] as const,
  /** The settings of git as they hold in a repository, or for all repositories. */
  gitSettings: (repoId: string | null) =>
    repoId === null ? (['git-settings'] as const) : (['repo', repoId, 'git-settings'] as const),
  gitHubAccount: ['github-account'] as const,
  gitHubSignIn: ['github-sign-in'] as const,
  /** Data from github.com, kept apart from `['repo', repoId]` so repository changes do not refetch it. */
  allGitHubData: ['github'] as const,
  gitHubData: (repoId: string) => ['github', repoId] as const,
  gitHubChecks: (repoId: string, commits: readonly string[]) =>
    ['github', repoId, 'checks', ...commits] as const,
  gitHubIssue: (repoId: string, issue: number) => ['github', repoId, 'issue', issue] as const,
  gitHubPullRequests: (repoId: string) => ['github', repoId, 'pull-requests'] as const,
  gitHubPullRequest: (repoId: string, number: number) => ['github', repoId, 'pull-request', number] as const,
  gitHubBranchPullRequest: (repoId: string, branch: string) =>
    ['github', repoId, 'branch-pull-request', branch] as const,
  repositories: ['repos'] as const,
  repository: (repoId: string) => ['repo', repoId] as const,
  operation: (repoId: string) => ['repo', repoId, 'operation'] as const,
  status: (repoId: string) => ['repo', repoId, 'status'] as const,
  sharedIndex: (repoId: string) => ['repo', repoId, 'shared-index'] as const,
  commitMessage: (repoId: string) => ['repo', repoId, 'commit-message'] as const,
  remotes: (repoId: string) => ['repo', repoId, 'remotes'] as const,
  pushPreview: (repoId: string, branch: string, remote: string) =>
    ['repo', repoId, 'push-preview', branch, remote] as const,
  gitHub: (repoId: string) => ['repo', repoId, 'github'] as const,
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
    full: boolean,
  ) => ['repo', repoId, 'hunks', from, to, path, oldPath, whitespace, full] as const,
  bufferHunks: (
    repoId: string,
    from: string,
    path: string,
    oldPath: string | null,
    whitespace: string,
    encoding: string | null,
    version: number,
  ) => ['repo', repoId, 'buffer-hunks', from, path, oldPath, whitespace, encoding, version] as const,
  /** Hunks between a side of a merge and its result; `identity` names the side's text, `version` the edit. */
  mergeHunks: (
    repoId: string,
    path: string,
    side: string,
    identity: string,
    whitespace: string,
    version: number,
  ) => ['repo', repoId, 'merge-hunks', path, side, identity, whitespace, version] as const,
  untracked: (repoId: string, dir: string) => ['repo', repoId, 'untracked', dir] as const,
  trackedFiles: (repoId: string) => ['repo', repoId, 'tracked-files'] as const,
  changedFiles: (repoId: string, from: string, to: string, paths: readonly string[]) =>
    ['repo', repoId, 'changed-files', from, to, paths] as const,
  refs: (repoId: string) => ['repo', repoId, 'refs'] as const,
  logs: (repoId: string) => ['repo', repoId, 'log'] as const,
  log: (repoId: string, query: LogQuery) => ['repo', repoId, 'log', query] as const,
  commit: (repoId: string, id: string) => ['repo', repoId, 'commit', id] as const,
  authors: (repoId: string) => ['repo', repoId, 'authors'] as const,
  tracking: (repoId: string, branches: readonly string[]) => ['repo', repoId, 'tracking', branches] as const,
  favourites: (repoId: string) => ['repo', repoId, 'favourites'] as const,
  stashes: (repoId: string) => ['repo', repoId, 'stashes'] as const,
  discards: (repoId: string) => ['repo', repoId, 'discards'] as const,
  lostCommits: (repoId: string) => ['repo', repoId, 'lost-commits'] as const,
  worktrees: (repoId: string) => ['repo', repoId, 'worktrees'] as const,
  submodules: (repoId: string) => ['repo', repoId, 'submodules'] as const,
  difftool: (whitespace: WhitespaceMode, full: boolean, encoding: string | null) =>
    ['difftool', whitespace, full, encoding] as const,
  comparison: (repoId: string, a: string, b: string, mode: CompareMode) =>
    ['repo', repoId, 'comparison', a, b, mode] as const,
  tree: (repoId: string, rev: string | null, dir: string) => ['repo', repoId, 'tree', rev, dir] as const,
  fileHistory: (repoId: string, rev: string, path: string) =>
    ['repo', repoId, 'file-history', rev, path] as const,
  lineHistory: (repoId: string, rev: string, path: string, start: number, end: number) =>
    ['repo', repoId, 'line-history', rev, path, start, end] as const,
  lineDiff: (repoId: string, rev: string, path: string, start: number, end: number, commit: string) =>
    ['repo', repoId, 'line-diff', rev, path, start, end, commit] as const,
};
