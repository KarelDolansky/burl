import { useCallback, useMemo } from 'react';
import { useRepositoryStates, useStateValue } from '../app/useRepositoryState';

const stateName = 'changes.commit-draft';
const storageKey = (repoId: string) => `burl.commit-draft.${repoId}`;

/**
 * The commit message being written, null while there is none. It is kept per repository, also for a reload of the
 * window.
 */
export function useCommitDraft(repoId: string) {
  const state = useRepositoryStates().of(repoId);
  const stored = sessionStorage.getItem(storageKey(repoId));
  const draft = useStateValue(state, stateName, stored);

  const change = useCallback(
    (text: string) => {
      const next = text === '' ? null : text;
      if (next === null) {
        sessionStorage.removeItem(storageKey(repoId));
      } else {
        sessionStorage.setItem(storageKey(repoId), next);
      }
      state.set(stateName, next);
    },
    [repoId, state],
  );

  /** Puts a message back into the box, in front of what the user wrote meanwhile. */
  const restore = useCallback(
    (message: string) => {
      const current = state.get(stateName, sessionStorage.getItem(storageKey(repoId)))?.trim() ?? '';
      change(current === '' || current === message ? message : `${message}\n\n${current}`);
    },
    [change, repoId, state],
  );

  /** Changes the draft unless it is no longer `expected`: the user went on writing meanwhile. */
  const replace = useCallback(
    (expected: string | null, text: string) => {
      if (state.get(stateName, sessionStorage.getItem(storageKey(repoId))) === expected) {
        change(text);
      }
    },
    [change, repoId, state],
  );

  return useMemo(() => ({ draft, change, replace, restore }), [draft, change, replace, restore]);
}
