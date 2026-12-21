import { useQueryClient } from '@tanstack/react-query';
import { useCallback, useRef, useState } from 'react';
import {
  commitChanges,
  discardPaths,
  stageLines as stageLinesOf,
  stagePaths,
  undoDiscard,
  unstagePaths,
  type CommandSetting,
  type CommitResult,
  type LinesSelection,
} from '../api/changes';
import { ApiError } from '../api/problem';
import { queryKeys } from '../api/queryKeys';
import { useEditBuffers } from '../edit/useEditBuffers';

/** A discard that can be undone. */
export interface UndoableDiscard {
  backupId: string;
  paths: string[];
}

/** A discard whose files are too large to copy; the user may discard them without undo. */
export interface OversizedDiscard {
  paths: string[];
  totalBytes: number;
  maxBytes: number;
}

/** Which write failed: a commit (shown at the message box) or a change of files (shown above the list). */
export interface WriteFailure {
  kind: 'commit' | 'change';
  error: Error;
}

/** A write refused because the repository defines programs the user has not trusted; `retry` runs it again. */
export interface TrustRequest {
  settings: CommandSetting[];
  retry: () => void;
}

function asError(error: unknown): Error {
  return error instanceof Error ? error : new Error(String(error));
}

/**
 * Stages, unstages and discards working-tree changes of a repository, one write at a time. Afterwards every query
 * of the repository is refetched, because the index and the working tree changed. A write refused for trust becomes
 * a {@link TrustRequest}, a discard too large to copy an {@link OversizedDiscard}; other failures are kept in
 * `failure` until dismissed or the next write.
 */
export function useWorkingTreeWrites(repoId: string) {
  const queryClient = useQueryClient();
  const buffers = useEditBuffers();
  const running = useRef(false);
  const [pending, setPending] = useState(false);
  const [failure, setFailure] = useState<WriteFailure | null>(null);
  const [trustRequest, setTrustRequest] = useState<TrustRequest | null>(null);
  const [oversized, setOversized] = useState<OversizedDiscard | null>(null);
  const [undoable, setUndoable] = useState<UndoableDiscard | null>(null);

  const run = useCallback(
    async (kind: WriteFailure['kind'], write: () => Promise<void>, retry: () => void): Promise<void> => {
      if (running.current) {
        return;
      }
      running.current = true;
      setPending(true);
      setFailure(null);
      try {
        await write();
      } catch (error) {
        if (error instanceof ApiError && error.kind === 'writes-not-allowed') {
          setTrustRequest({
            settings: [
              ...(error.problem?.commandSettings ?? []),
              ...(error.problem?.writeCommandSettings ?? []),
            ],
            retry,
          });
        } else {
          setFailure({ kind, error: asError(error) });
        }
      } finally {
        running.current = false;
        setPending(false);
        await queryClient.invalidateQueries({ queryKey: queryKeys.repository(repoId) });
      }
    },
    [queryClient, repoId],
  );

  const perform = useCallback(
    (write: () => Promise<void>, kind: WriteFailure['kind'] = 'change') => {
      const attempt = () => {
        void run(kind, write, attempt);
      };
      attempt();
    },
    [run],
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
      const write = async () => {
        try {
          const result = await discardPaths(repoId, paths, withoutBackup);
          for (const path of result.paths) {
            buffers.discard(repoId, path);
          }
          setUndoable(result.backupId === null ? null : { backupId: result.backupId, paths: result.paths });
        } catch (error) {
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
    [buffers, perform, repoId],
  );

  const undo = useCallback(() => {
    if (undoable === null) {
      return;
    }
    const { backupId } = undoable;
    const write = async () => {
      await undoDiscard(repoId, backupId);
      setUndoable(null);
    };
    perform(write);
  }, [perform, repoId, undoable]);

  const stageLines = useCallback(
    (selection: LinesSelection, direction: 'stage' | 'unstage') => {
      perform(() => stageLinesOf(repoId, selection, direction));
    },
    [perform, repoId],
  );

  const commit = useCallback(
    (message: string, amend: boolean, onCommitted: (result: CommitResult) => void) => {
      perform(async () => {
        onCommitted(await commitChanges(repoId, message, amend));
      }, 'commit');
    },
    [perform, repoId],
  );

  return {
    pending,
    failure,
    trustRequest,
    oversized,
    undoable,
    stage,
    unstage,
    discard,
    undo,
    stageLines,
    commit,
    dismissFailure: useCallback(() => {
      setFailure(null);
    }, []),
    dismissTrustRequest: useCallback(() => {
      setTrustRequest(null);
    }, []),
    dismissOversized: useCallback(() => {
      setOversized(null);
    }, []),
    dismissUndo: useCallback(() => {
      setUndoable(null);
    }, []),
  };
}
