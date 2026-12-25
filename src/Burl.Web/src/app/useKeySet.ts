import { useCallback, useMemo } from 'react';
import { useRepositoryState } from './useRepositoryState';

const none: ReadonlySet<string> = new Set();

/**
 * A set of row keys of a repository, such as its folded groups, and a function that adds a key or removes it. It stays
 * when the view or the tab is left. `initial` must be the same on every render.
 */
export function useKeySet(
  repoId: string,
  name: string,
  initial: ReadonlySet<string> = none,
): [ReadonlySet<string>, (key: string) => void] {
  const [keys, setKeys] = useRepositoryState(repoId, name, initial);
  const toggle = useCallback(
    (key: string) => {
      setKeys((current) => {
        const next = new Set(current);
        if (!next.delete(key)) {
          next.add(key);
        }
        return next;
      });
    },
    [setKeys],
  );
  return useMemo(() => [keys, toggle], [keys, toggle]);
}
