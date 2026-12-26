import { api } from './client';
import { ensureOk, unwrap } from './problem';
import type { components } from './schema';

export type StashEntry = components['schemas']['StashEntry'];
export type LostCommit = components['schemas']['LostCommit'];
export type Worktree = components['schemas']['Worktree'];
export type Submodule = components['schemas']['Submodule'];
export type Comparison = components['schemas']['Comparison'];
export type CompareMode = components['schemas']['CompareMode'];

export async function fetchStashes(repoId: string, signal: AbortSignal): Promise<StashEntry[]> {
  return unwrap(
    'GET /api/repos/{repoId}/stashes',
    await api.GET('/api/repos/{repoId}/stashes', { params: { path: { repoId } }, signal }),
  );
}

/** Commits that only the reflogs still name, last lost first. */
export async function fetchLostCommits(repoId: string, signal: AbortSignal): Promise<LostCommit[]> {
  return unwrap(
    'GET /api/repos/{repoId}/lost-commits',
    await api.GET('/api/repos/{repoId}/lost-commits', { params: { path: { repoId } }, signal }),
  );
}

export async function fetchWorktrees(repoId: string, signal: AbortSignal): Promise<Worktree[]> {
  return unwrap(
    'GET /api/repos/{repoId}/worktrees',
    await api.GET('/api/repos/{repoId}/worktrees', { params: { path: { repoId } }, signal }),
  );
}

export async function fetchSubmodules(repoId: string, signal: AbortSignal): Promise<Submodule[]> {
  return unwrap(
    'GET /api/repos/{repoId}/submodules',
    await api.GET('/api/repos/{repoId}/submodules', { params: { path: { repoId } }, signal }),
  );
}

export async function fetchComparison(
  repoId: string,
  a: string,
  b: string,
  mode: CompareMode,
  signal: AbortSignal,
): Promise<Comparison> {
  return unwrap(
    'GET /api/repos/{repoId}/compare',
    await api.GET('/api/repos/{repoId}/compare', {
      params: { path: { repoId }, query: { a, b, mode } },
      signal,
    }),
  );
}

/**
 * Switches the working tree to a local branch; 422 `git-refused` when local changes would be overwritten. 409
 * `commits-left-behind` when no branch or tag has the checked-out commits, unless `leftCommit` is the last of them, which
 * the user agreed to leave. The same holds for the other two ways to check something out.
 */
export async function switchBranch(repoId: string, branch: string, leftCommit: string | null): Promise<void> {
  ensureOk(
    'POST /api/repos/{repoId}/branches/switch',
    await api.POST('/api/repos/{repoId}/branches/switch', {
      params: { path: { repoId } },
      body: { branch, leftCommit },
    }),
  );
}

/** Checks out a commit without a branch. */
export async function detachHead(repoId: string, commit: string, leftCommit: string | null): Promise<void> {
  ensureOk(
    'POST /api/repos/{repoId}/detach',
    await api.POST('/api/repos/{repoId}/detach', {
      params: { path: { repoId } },
      body: { commit, leftCommit },
    }),
  );
}

/** Creates a local branch at a commit id or full ref name; one created from `refs/remotes/…` tracks it. */
export async function createBranch(
  repoId: string,
  name: string,
  startPoint: string,
  switchTo: boolean,
  leftCommit: string | null,
): Promise<void> {
  ensureOk(
    'POST /api/repos/{repoId}/branches',
    await api.POST('/api/repos/{repoId}/branches', {
      params: { path: { repoId } },
      body: { name, startPoint, switchTo, leftCommit },
    }),
  );
}

/**
 * Deletes a local branch; 409 `branch-not-merged` when it has unmerged commits, unless `unmergedCommit` is the last one of
 * them, which the user agreed to lose.
 */
export async function deleteBranch(
  repoId: string,
  branch: string,
  unmergedCommit: string | null,
): Promise<void> {
  ensureOk(
    'POST /api/repos/{repoId}/branches/delete',
    await api.POST('/api/repos/{repoId}/branches/delete', {
      params: { path: { repoId } },
      body: { branch, unmergedCommit },
    }),
  );
}

export async function renameBranch(repoId: string, branch: string, newName: string): Promise<void> {
  ensureOk(
    'POST /api/repos/{repoId}/branches/rename',
    await api.POST('/api/repos/{repoId}/branches/rename', {
      params: { path: { repoId } },
      body: { branch, newName },
    }),
  );
}

export type ResetMode = components['schemas']['ResetMode'];

/**
 * Moves `branch` (the current one as the user saw it, null: a detached HEAD) from `head` to `target`. 409 `branch-changed`
 * when another branch is checked out, 409 `head-moved` when it is at another commit, 409 `commit-published` when a remote
 * branch contains a commit that leaves the branch, unless `evenIfPublished`.
 */
export async function resetBranch(
  repoId: string,
  branch: string | null,
  head: string,
  target: string,
  mode: ResetMode,
  evenIfPublished: boolean,
): Promise<void> {
  ensureOk(
    'POST /api/repos/{repoId}/reset',
    await api.POST('/api/repos/{repoId}/reset', {
      params: { path: { repoId } },
      body: { branch, head, target, mode, evenIfPublished },
    }),
  );
}

/** Tags a commit; with a message as an annotated tag. */
export async function createTag(
  repoId: string,
  name: string,
  commit: string,
  message: string | null,
): Promise<void> {
  ensureOk(
    'POST /api/repos/{repoId}/tags',
    await api.POST('/api/repos/{repoId}/tags', {
      params: { path: { repoId } },
      body: { name, commit, message },
    }),
  );
}

/** Deletes a tag; 409 `tag-moved` when it is not at `commit` any more. */
export async function deleteTag(repoId: string, name: string, commit: string): Promise<void> {
  ensureOk(
    'POST /api/repos/{repoId}/tags/delete',
    await api.POST('/api/repos/{repoId}/tags/delete', {
      params: { path: { repoId } },
      body: { name, commit },
    }),
  );
}
