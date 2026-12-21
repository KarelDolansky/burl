import { api } from './client';
import { ensureOk, unwrap } from './problem';
import type { components } from './schema';

export type DiscardResult = components['schemas']['DiscardResult'];
export type CommandSetting = components['schemas']['CommandSetting'];

/** Stages files or directories as they are in the working tree, deletions included. */
export async function stagePaths(repoId: string, paths: readonly string[]): Promise<void> {
  ensureOk(
    'POST /api/repos/{repoId}/stage',
    await api.POST('/api/repos/{repoId}/stage', {
      params: { path: { repoId } },
      body: { paths: [...paths] },
    }),
  );
}

/** Puts the index entries of files or directories back to HEAD. */
export async function unstagePaths(repoId: string, paths: readonly string[]): Promise<void> {
  ensureOk(
    'POST /api/repos/{repoId}/unstage',
    await api.POST('/api/repos/{repoId}/unstage', {
      params: { path: { repoId } },
      body: { paths: [...paths] },
    }),
  );
}

/** Discards unstaged changes; the files are copied first unless `withoutBackup` (413 when they are too large). */
export async function discardPaths(
  repoId: string,
  paths: readonly string[],
  withoutBackup: boolean,
): Promise<DiscardResult> {
  return unwrap(
    'POST /api/repos/{repoId}/discard',
    await api.POST('/api/repos/{repoId}/discard', {
      params: { path: { repoId } },
      body: { paths: [...paths], withoutBackup },
    }),
  );
}

/** Puts the files of a discard back; 409 when one of them changed since. */
export async function undoDiscard(repoId: string, backupId: string): Promise<void> {
  ensureOk(
    'POST /api/repos/{repoId}/discard/{backupId}/undo',
    await api.POST('/api/repos/{repoId}/discard/{backupId}/undo', { params: { path: { repoId, backupId } } }),
  );
}

export type CommitResult = components['schemas']['CommitResult'];

/** Commits what is staged, or replaces the last commit (`amend`); 422 `commit-refused` with git's output. */
export async function commitChanges(repoId: string, message: string, amend: boolean): Promise<CommitResult> {
  return unwrap(
    'POST /api/repos/{repoId}/commit',
    await api.POST('/api/repos/{repoId}/commit', { params: { path: { repoId } }, body: { message, amend } }),
  );
}
