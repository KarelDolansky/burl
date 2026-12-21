import { useQueryClient } from '@tanstack/react-query';
import { useCallback, useRef, useState } from 'react';
import type { CommandSetting } from '../api/changes';
import { ApiError } from '../api/problem';
import { queryKeys } from '../api/queryKeys';

/** A write refused because the repository defines programs the user has not trusted; `retry` runs it again. */
export interface TrustRequest {
  settings: CommandSetting[];
  retry: () => void;
}

/** A failed write; `kind` says where it is shown. */
export interface WriteFailure<Kind extends string> {
  kind: Kind;
  error: Error;
}

function asError(error: unknown): Error {
  return error instanceof Error ? error : new Error(String(error));
}

/**
 * Runs writes to a repository one at a time. Afterwards every query of the repository is refetched, because the
 * write may have changed anything. A write refused for trust becomes a {@link TrustRequest} that can run it again;
 * other failures are kept until dismissed or the next write.
 */
export function useWriteRunner<Kind extends string>(repoId: string) {
  const queryClient = useQueryClient();
  const running = useRef(false);
  const [pending, setPending] = useState(false);
  const [failure, setFailure] = useState<WriteFailure<Kind> | null>(null);
  const [trustRequest, setTrustRequest] = useState<TrustRequest | null>(null);

  const run = useCallback(
    async (kind: Kind, write: () => Promise<void>, retry: () => void): Promise<void> => {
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

  /** Runs `write`; a trust refusal offers to run it again once the repository is trusted. */
  const perform = useCallback(
    (kind: Kind, write: () => Promise<void>) => {
      const attempt = () => {
        void run(kind, write, attempt);
      };
      attempt();
    },
    [run],
  );

  return {
    pending,
    failure,
    trustRequest,
    perform,
    dismissFailure: useCallback(() => {
      setFailure(null);
    }, []),
    dismissTrustRequest: useCallback(() => {
      setTrustRequest(null);
    }, []),
  };
}
