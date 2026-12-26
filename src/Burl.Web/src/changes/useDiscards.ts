import { useQuery } from '@tanstack/react-query';
import { fetchDiscards, type UndoableDiscard } from '../api/changes';
import { queryKeys } from '../api/queryKeys';

/** What was done to the files of a discard, to follow "were" or a time. */
export const discardCauses: Record<UndoableDiscard['cause'], string> = {
  Discard: 'discarded',
  TakeSide: 'replaced with one side of a conflict',
  SkipCommit: 'replaced when a commit was skipped',
  Abort: 'replaced when an operation was aborted',
};

/** The discards of a repository whose copies are still kept. */
export function useDiscards(repoId: string) {
  return useQuery({
    queryKey: queryKeys.discards(repoId),
    queryFn: ({ signal }) => fetchDiscards(repoId, signal),
    staleTime: 0,
  });
}
