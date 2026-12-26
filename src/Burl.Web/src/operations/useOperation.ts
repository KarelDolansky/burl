import { useQuery } from '@tanstack/react-query';
import { fetchOperation, type OperationDetails, type OperationKind } from '../api/operations';
import { queryKeys } from '../api/queryKeys';
import { useRepositoryStatus } from '../app/useRepositoryStatus';

/** Their names in the middle of a sentence. */
export const operationNames: Record<OperationKind, string> = {
  Merge: 'merge',
  Rebase: 'rebase',
  CherryPick: 'cherry-pick',
  Revert: 'revert',
};

/** The operation in progress, with its details once they are loaded. */
export interface CurrentOperation {
  kind: OperationKind;
  details: OperationDetails | undefined;
}

/** The merged commit, or the one the operation stopped at; null when there is none, and until the details are read. */
export function stoppedAt(operation: CurrentOperation | null): string | null {
  return operation?.details?.stoppedAt ?? operation?.details?.incoming ?? null;
}

/** The commit a cherry-pick or revert of several commits stopped at is made or left out, and the remaining ones wait. */
export function waitsToContinue({ kind, details }: CurrentOperation): boolean {
  return (kind === 'CherryPick' || kind === 'Revert') && details?.incoming === null;
}

/** A commit was made since a cherry-pick or revert of several commits stopped, so aborting takes none of them back. */
export function abortKeepsCommits({ details }: CurrentOperation, head: string | null): boolean {
  const stopped = details?.headWhenStopped ?? null;
  return stopped !== null && stopped !== head;
}

function isOperationKind(operation: string): operation is OperationKind {
  return operation in operationNames;
}

/**
 * The repository's status and the operation in progress (null for none, or for one Burl does not run, such as
 * a bisect).
 */
export function useOperation(repoId: string) {
  const status = useRepositoryStatus(repoId);
  const running = status.data?.operation ?? null;
  const kind = running !== null && isOperationKind(running) ? running : null;
  const details = useQuery({
    queryKey: queryKeys.operation(repoId),
    queryFn: ({ signal }) => fetchOperation(repoId, signal),
    enabled: kind !== null,
  });
  const operation: CurrentOperation | null = kind === null ? null : { kind, details: details.data };
  return { status: status.data, operation, error: details.error };
}
