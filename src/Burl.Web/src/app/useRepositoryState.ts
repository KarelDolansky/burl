import { useCallback, useContext, useSyncExternalStore, type SetStateAction } from 'react';
import type { RepositoryState, RepositoryStates } from './repositoryStates';
import { RepositoryStatesContext } from './repositoryStatesContext';

export function useRepositoryStates(): RepositoryStates {
  const states = useContext(RepositoryStatesContext);
  if (states === null) {
    throw new Error('useRepositoryStates needs a RepositoryStatesProvider.');
  }
  return states;
}

/** The value under `name` in `state`. `initial` must be the same on every render. */
export function useStateValue<T>(state: RepositoryState, name: string, initial: T): T {
  return useSyncExternalStore(state.subscribe, () => state.get(name, initial));
}

/**
 * Like `useState`, but the value belongs to the repository and stays when the view or the tab is left. `initial` must
 * be the same on every render.
 */
export function useRepositoryState<T>(
  repoId: string,
  name: string,
  initial: T,
): [T, (action: SetStateAction<T>) => void] {
  const state = useRepositoryStates().of(repoId);
  const set = useCallback(
    (action: SetStateAction<T>) => {
      state.set(name, action instanceof Function ? action(state.get(name, initial)) : action);
    },
    [state, name, initial],
  );
  return [useStateValue(state, name, initial), set];
}
