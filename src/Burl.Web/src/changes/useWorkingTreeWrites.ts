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
import { pathsWithConflictMarkers, takeConflictSide, type ConflictSide } from '../api/operations';
import { ApiError } from '../api/problem';
import { useRepositoryState } from '../app/useRepositoryState';
import { useWriteRunner } from '../app/useWriteRunner';
import { useEditBuffers } from '../edit/useEditBuffers';
import { useCommitDraft } from './useCommitDraft';

/** The last discard, offered to undo until another one or until it is dismissed. */
export interface LastDiscard {
  backupId: string;
  paths: string[];
}

/** A discard whose files are too large to copy; the user may discard them without undo. */
export interface OversizedDiscard {
  paths: string[];
  totalBytes: number;
  maxBytes: number;
}

/** A commit to undo that a remote branch contains already; the user may undo it all the same. */
export interface PublishedCommit {
  commit: string;
  remoteBranch: string;
}

/** Conflicted files about to be marked as resolved whose content still has conflict markers. */
export interface MarkedConflicts {
  paths: string[];
  marked: string[];
}

/**
 * Stages, unstages, discards and commits changes of a repository through {@link useWriteRunner}. A discard too large
 * to copy becomes an {@link OversizedDiscard}; a commit's failure is kept apart from the others, to show it at the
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

  const discard = useCallback(
    (paths: readonly string[], withoutBackup = false) => {
      const finish = (result: DiscardResult) => {
        for (const path of result.paths) {
          buffers.discard(repoId, path);
        }
        setUndoable(result.backupId === null ? null : { backupId: result.backupId, paths: result.paths });
      };
      const write = async () => {
        try {
          finish(await discardPaths(repoId, paths, withoutBackup));
        } catch (error) {
          if (error instanceof ApiError && error.problem?.discarded !== undefined) {
            finish(error.problem.discarded);
          }
          if (error instanceof ApiError && error.kind === 'discard-too-large') {
            setOversized({
              paths: [...paths],
              totalBytes: error.problem?.totalBytes ?? 0,
              maxBytes: error.problem?.maxBytes ?? 0,
            });
            return;
          }
          throw error;
        }
      };
      perform(write);
    },
    [buffers, perform, repoId, setOversized, setUndoable],
  );

  const undo = useCallback(() => {
    if (undoable === null) {
      return;
    }
    const { backupId } = undoable;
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
    (paths: readonly string[], side: ConflictSide) => {
      perform(async () => {
        await takeConflictSide(repoId, paths, side);
        for (const path of paths) {
          buffers.discard(repoId, path);
        }
      });
    },
    [buffers, perform, repoId],
  );

  const commit = useCallback(
    (message: string, amend: boolean, onCommitted: (result: CommitResult) => void) => {
      perform(async () => {
        onCommitted(await commitChanges(repoId, message, amend));
      }, 'commit');
    },
    [perform, repoId],
  );

  const undoCommit = useCallback(
    (commitId: string, evenIfPublished = false) => {
      perform(async () => {
        setPublishedCommit(null);
        try {
          restoreMessage((await undoCommitOf(repoId, commitId, evenIfPublished)).message);
        } catch (error) {
          if (error instanceof ApiError && error.kind === 'commit-published') {
            setPublishedCommit({
              commit: commitId,
              remoteBranch: error.problem?.remoteBranch ?? 'a remote branch',
            });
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
