import { useQuery } from '@tanstack/react-query';
import { fetchOperation, type OperationDetails } from '../api/operations';
import { queryKeys } from '../api/queryKeys';
import { fetchSummary } from '../api/repositories';

/** The operations Burl starts, concludes and aborts. */
export type OperationKind = 'Merge' | 'Rebase' | 'CherryPick' | 'Revert';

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

function isOperationKind(operation: string): operation is OperationKind {
  return operation in operationNames;
}

/**
 * The repository's summary and the operation in progress (null for none, or for one Burl does not run, such as
 * a bisect).
 */
export function useOperation(repoId: string) {
  const summary = useQuery({
    queryKey: queryKeys.summary(repoId),
    queryFn: ({ signal }) => fetchSummary(repoId, signal),
  });
  const running = summary.data?.operation ?? null;
  const kind = running !== null && isOperationKind(running) ? running : null;
  const details = useQuery({
    queryKey: queryKeys.operation(repoId),
    queryFn: ({ signal }) => fetchOperation(repoId, signal),
    enabled: kind !== null,
  });
  const operation: CurrentOperation | null = kind === null ? null : { kind, details: details.data };
  return { summary: summary.data, operation, error: details.error };
}
