import { useQuery } from '@tanstack/react-query';
import { fetchOperation, type OperationDetails } from '../api/operations';
import { queryKeys } from '../api/queryKeys';
import { fetchSummary } from '../api/repositories';

/** The merge or rebase in progress, with its details once they are loaded. */
export type CurrentOperation =
  | { kind: 'Merge'; details: OperationDetails | undefined }
  | { kind: 'Rebase'; details: OperationDetails | undefined };

/**
 * The repository's summary and the merge or rebase in progress (null for none, or for an operation Burl does not run,
 * such as a cherry-pick).
 */
export function useOperation(repoId: string) {
  const summary = useQuery({ queryKey: queryKeys.summary(repoId), queryFn: () => fetchSummary(repoId) });
  const kind = summary.data?.operation;
  const running = kind === 'Merge' || kind === 'Rebase';
  const details = useQuery({
    queryKey: queryKeys.operation(repoId),
    queryFn: () => fetchOperation(repoId),
    enabled: running,
  });
  const operation: CurrentOperation | null = running ? { kind, details: details.data } : null;
  return { summary: summary.data, operation, error: details.error };
}
