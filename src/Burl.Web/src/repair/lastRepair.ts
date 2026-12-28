import type { HeadTarget } from '../api/repair';
import { useRepositoryState } from '../app/useRepositoryState';

/** The last repair of a repository that can be undone. */
export type LastRepair = { id: string; file: 'index' } | { id: string; file: 'HEAD'; target: HeadTarget };

/** The name of the state in {@link useRepositoryStates}. */
export const lastRepairState = 'repair.last';

export function useLastRepair(repoId: string) {
  return useRepositoryState<LastRepair | null>(repoId, lastRepairState, null);
}
