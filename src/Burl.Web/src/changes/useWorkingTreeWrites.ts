import { useCallback } from 'react';
import {
  commitChanges,
  discardPaths,
  stageLines as stageLinesOf,
  stagePaths,
  undoCommit as undoCommitOf,
  undoDiscard,
  unstagePaths,
  type CommitResult,
  type DiscardResult,
  type LinesSelection,
} from '../api/changes';
import {
  pathsWithConflictMarkers,
  takeConflictSide,
  type ConflictSide,
  type OperationInProgress,
  type SeenOperation,
} from '../api/operations';
import { ApiError } from '../api/problem';
import { publishedOn, type PublishedOn } from '../app/publishedOn';
import { useRepositoryState } from '../app/useRepositoryState';
import { useWriteRunner } from '../app/useWriteRunner';
import { useEditBuffers } from '../edit/useEditBuffers';
import { oversizedOf, type Oversized } from './oversized';
import { useCommitDraft } from './useCommitDraft';

/** The last discard or conflicted files replaced with one side, shown until another one or until it is dismissed. */
export interface LastDiscard {
  /** Undoes it; null when nothing was copied. */
  backupId: string | null;
  paths: string[];
  /** The files that git takes for changed all the same. */
  stillChanged: string[];
  cause: 'Discard' | 'TakeSide';
}

/** Files too large to copy that were to be discarded, or replaced with `side`; the user may do it without undo. */
export interface OversizedDiscard extends Oversized {
  paths: string[];
  side: ConflictSide | null;
}

/** A commit to undo that a remote branch contains already; the user may undo it all the same. */
export interface PublishedCommit extends PublishedOn {
  /** The branch it is to leave, or null for a detached HEAD. */
  branch: string | null;
  commit: string;
}

/** Conflicted files about to be marked as resolved whose content still has conflict markers. */
export interface MarkedConflicts {
  paths: string[];
  marked: string[];
}

/**
 * Stages, unstages, discards and commits changes of a repository through {@link useWriteRunner}. Files too large to
 * copy before they are discarded or replaced become an {@link OversizedDiscard}; a commit's failure is kept apart from the others, to show it at the
 * message box. Marking conflicts as resolved stages them, after asking about files that still have conflict markers
 * ({@link MarkedConflicts}). Undoing the last commit puts its message back into the message box, after asking when the
 * commit is pushed ({@link PublishedCommit}).
 */
export function useWorkingTreeWrites(repoId: string) {
  const buffers = useEditBuffers();
  const runner = useWriteRunner<'commit' | 'change'>(repoId, 'changes');
  const { perform: performAs } = runner;
  const [oversized, setOversized] = useRepositoryState<OversizedDiscard | null>(
    repoId,
    'changes.oversized',
    null,
  );
  const [undoable, setUndoable] = useRepositoryState<LastDiscard | null>(repoId, 'changes.undoable', null);
  const [markedConflicts, setMarkedConflicts] = useRepositoryState<MarkedConflicts | null>(
    repoId,
    'changes.marked-conflicts',
    null,
  );
  const [publishedCommit, setPublishedCommit] = useRepositoryState<PublishedCommit | null>(
    repoId,
    'changes.published-commit',
    null,
  );
  const { restore: restoreMessage } = useCommitDraft(repoId);
  const perform = useCallback(
    (write: () => Promise<void>, kind: 'commit' | 'change' = 'change') => {
      performAs(kind, write);
    },
    [performAs],
  );

  const stage = useCallback(
    (paths: readonly string[]) => {
      const write = () => stagePaths(repoId, paths);
      perform(write);
    },
    [perform, repoId],
  );

  const unstage = useCallback(
    (paths: readonly string[]) => {
      const write = () => unstagePaths(repoId, paths);
      perform(write);
    },
    [perform, repoId],
  );

  /** Runs a write that takes files away: their unsaved edits go too, and the write can be undone. */
  const takeAway = useCallback(
    (paths: readonly string[], side: ConflictSide | null, run: () => Promise<DiscardResult>) => {
      const finish = (result: DiscardResult) => {
        for (const path of result.paths) {
          buffers.discard(repoId, path);
        }
        setUndoable(
          result.backupId === null && result.stillChanged.length === 0
            ? null
            : { ...result, cause: side === null ? 'Discard' : 'TakeSide' },
        );
      };
      const write = async () => {
        try {
          finish(await run());
        } catch (error) {
          if (error instanceof ApiError && error.problem?.discarded !== undefined) {
            finish(error.problem.discarded);
          }
          const oversizedFiles = oversizedOf(error);
          if (oversizedFiles !== null) {
            setOversized({ ...oversizedFiles, paths: [...paths], side });
            return;
          }
          throw error;
        }
      };
      perform(write);
    },
    [buffers, perform, repoId, setOversized, setUndoable],
  );

  const discard = useCallback(
    (paths: readonly string[], withoutBackup = false) => {
      takeAway(paths, null, () => discardPaths(repoId, paths, withoutBackup));
    },
    [repoId, takeAway],
  );

  const undo = useCallback(() => {
    const backupId = undoable?.backupId ?? null;
    if (backupId === null) {
      return;
    }
    const write = async () => {
      await undoDiscard(repoId, backupId);
      setUndoable((current) => (current?.backupId === backupId ? null : current));
    };
    perform(write);
  }, [perform, repoId, setUndoable, undoable]);

  const stageLines = useCallback(
    (selection: LinesSelection, direction: 'stage' | 'unstage') => {
      perform(() => stageLinesOf(repoId, selection, direction));
    },
    [perform, repoId],
  );

  const resolve = useCallback(
    (paths: readonly string[], evenWithMarkers = false) => {
      perform(async () => {
        setMarkedConflicts(null);
        if (!evenWithMarkers) {
          const marked = await pathsWithConflictMarkers(repoId, paths);
          if (marked.length > 0) {
            setMarkedConflicts({ paths: [...paths], marked });
            return;
          }
        }
        await stagePaths(repoId, paths);
      });
    },
    [perform, repoId, setMarkedConflicts],
  );

  const takeSide = useCallback(
    (paths: readonly string[], side: ConflictSide, withoutBackup = false) => {
      takeAway(paths, side, () => takeConflictSide(repoId, paths, side, withoutBackup));
    },
    [repoId, takeAway],
  );

  const commit = useCallback(
    (
      branch: string | null,
      seen: SeenOperation<OperationInProgress> | null,
      message: string,
      amends: string | null,
      onCommitted: (result: CommitResult) => void,
    ) => {
      perform(async () => {
        onCommitted(await commitChanges(repoId, branch, seen, message, amends));
      }, 'commit');
    },
    [perform, repoId],
  );

  const undoCommit = useCallback(
    (branch: string | null, commitId: string, evenIfPublished = false) => {
      perform(async () => {
        setPublishedCommit(null);
        try {
          restoreMessage((await undoCommitOf(repoId, branch, commitId, evenIfPublished)).message);
        } catch (error) {
          const published = publishedOn(error);
          if (published !== null) {
            setPublishedCommit({ branch, commit: commitId, ...published });
            return;
          }
          throw error;
        }
      }, 'commit');
    },
    [perform, repoId, restoreMessage, setPublishedCommit],
  );

  return {
    pending: runner.pending,
    failure: runner.failure,
    trustRequest: runner.trustRequest,
    oversized,
    undoable,
    markedConflicts,
    publishedCommit,
    stage,
    unstage,
    discard,
    undo,
    stageLines,
    resolve,
    takeSide,
    commit,
    undoCommit,
    dismissFailure: runner.dismissFailure,
    dismissTrustRequest: runner.dismissTrustRequest,
    dismissOversized: useCallback(() => {
      setOversized(null);
    }, [setOversized]),
    dismissMarkedConflicts: useCallback(() => {
      setMarkedConflicts(null);
    }, [setMarkedConflicts]),
    dismissPublishedCommit: useCallback(() => {
      setPublishedCommit(null);
    }, [setPublishedCommit]),
    dismissUndo: useCallback(() => {
      setUndoable(null);
    }, [setUndoable]),
  };
}
