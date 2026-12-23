import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { queryKeys } from '../api/queryKeys';
import { fetchTextHunks, type Hunk } from '../api/repositories';
import type { Preferences } from '../api/settings';
import { useDebouncedValue } from '../ui/useDebouncedValue';

const hunksDelay = 300;
const noHunks: Hunk[] = [];

/**
 * Hunks from git between two texts, one of which is the result of a merge, for one gutter of its view. `current` says
 * whether they already describe the edit `version` of the result.
 */
export function useMergeHunks(
  repoId: string,
  path: string,
  /** The side compared with the result, and which text it is now. */
  side: { name: string; identity: string },
  /** Read when the comparison starts. */
  texts: () => { oldContent: string; newContent: string },
  whitespace: Preferences['whitespace'],
  version: number,
) {
  const settled = useDebouncedValue(version, hunksDelay);
  const query = useQuery({
    queryKey: queryKeys.mergeHunks(repoId, path, side.name, side.identity, whitespace, settled),
    queryFn: ({ signal }) => fetchTextHunks(repoId, { ...texts(), whitespace }, signal),
    placeholderData: keepPreviousData,
  });
  return {
    hunks: query.data?.hunks ?? noHunks,
    current: settled === version && query.data !== undefined && !query.isPlaceholderData,
    error: query.error,
  };
}
