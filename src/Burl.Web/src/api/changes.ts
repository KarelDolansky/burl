import { api } from './client';
import type { OperationInProgress, SeenOperation } from './operations';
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

export type UndoableDiscard = components['schemas']['UndoableDiscard'];

/** The discards that can still be undone, newest first. */
export async function fetchDiscards(repoId: string, signal: AbortSignal): Promise<UndoableDiscard[]> {
  return unwrap(
    'GET /api/repos/{repoId}/discard',
    await api.GET('/api/repos/{repoId}/discard', { params: { path: { repoId } }, signal }),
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
export type CommitMessageHelp = components['schemas']['CommitMessageHelp'];

/** The commit template and the messages of the last commits. */
export async function fetchCommitMessageHelp(
  repoId: string,
  signal: AbortSignal,
): Promise<CommitMessageHelp> {
  return unwrap(
    'GET /api/repos/{repoId}/commit-message',
    await api.GET('/api/repos/{repoId}/commit-message', { params: { path: { repoId } }, signal }),
  );
}

/**
 * Commits what is staged on `branch` (null: a detached HEAD), or replaces the commit `amends` with it; 422
 * `commit-refused` with git's output, 409 `branch-changed` when another branch is checked out, 409 `operation-moved-on`
 * when the operation in progress is not the one that was `seen`, 409 `head-moved` when `amends` is not HEAD any more.
 */
export async function commitChanges(
  repoId: string,
  branch: string | null,
  seen: SeenOperation<OperationInProgress> | null,
  message: string,
  amends: string | null,
): Promise<CommitResult> {
  return unwrap(
    'POST /api/repos/{repoId}/commit',
    await api.POST('/api/repos/{repoId}/commit', {
      params: { path: { repoId } },
      body: {
        branch,
        message,
        amends,
        operation: seen?.operation ?? null,
        stoppedAt: seen?.stoppedAt ?? null,
      },
    }),
  );
}

export type UndoneCommit = components['schemas']['UndoneCommit'];

/**
 * Takes the last commit off `branch` (null: a detached HEAD) and keeps its changes staged. 409 `branch-changed` when
 * another branch is checked out, 409 `head-moved` when `commit` is not HEAD any more, 409 `commit-published` when a remote branch contains it, unless `evenIfPublished`.
 */
export async function undoCommit(
  repoId: string,
  branch: string | null,
  commit: string,
  evenIfPublished: boolean,
): Promise<UndoneCommit> {
  return unwrap(
    'POST /api/repos/{repoId}/commit/undo',
    await api.POST('/api/repos/{repoId}/commit/undo', {
      params: { path: { repoId } },
      body: { branch, commit, evenIfPublished },
    }),
  );
}

type Hunk = components['schemas']['Hunk'];

/** Lines of one file picked in the diff the user saw. */
export interface LinesSelection {
  path: string;
  /** The hunks of that diff, so the host can tell when the file changed since. */
  hunks: Hunk[];
  removed: number[];
  added: number[];
}

/** Stages (index ← working tree) or unstages (index → HEAD) selected lines; 409 `diff-changed` when stale. */
export async function stageLines(
  repoId: string,
  selection: LinesSelection,
  direction: 'stage' | 'unstage',
): Promise<void> {
  if (direction === 'stage') {
    ensureOk(
      'POST /api/repos/{repoId}/stage-lines',
      await api.POST('/api/repos/{repoId}/stage-lines', { params: { path: { repoId } }, body: selection }),
    );
  } else {
    ensureOk(
      'POST /api/repos/{repoId}/unstage-lines',
      await api.POST('/api/repos/{repoId}/unstage-lines', { params: { path: { repoId } }, body: selection }),
    );
  }
}
