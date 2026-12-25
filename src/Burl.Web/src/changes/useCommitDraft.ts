import { useCallback, useMemo, useState } from 'react';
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

  /** Writes `text` into the box unless the user has written something. */
  const fill = useCallback(
    (text: string) => {
      const current = state.get(stateName, sessionStorage.getItem(storageKey(repoId)));
      if (current === null || current.trim() === '') {
        change(text);
      }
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

  return useMemo(() => ({ draft, change, fill, replace, restore }), [draft, change, fill, replace, restore]);
}

/** The commit that the next one replaces. */
export interface Amendment {
  commit: string;
  /** Its message is still to be read and filled in, because nothing was written when the user chose to amend. */
  fills: boolean;
  /** The message that was filled in. */
  message: string | null;
}

const amendmentName = 'changes.amendment';
const amendmentKey = (repoId: string) => `burl.commit-amendment.${repoId}`;

/** What the user chose to amend, or null. It is kept like the draft, which may hold the message of that commit. */
export function useAmendment(repoId: string): [Amendment | null, (next: Amendment | null) => void] {
  const state = useRepositoryStates().of(repoId);
  const [stored] = useState(() => {
    const text = sessionStorage.getItem(amendmentKey(repoId));
    return text === null ? null : (JSON.parse(text) as Amendment);
  });
  const change = useCallback(
    (next: Amendment | null) => {
      if (next === null) {
        sessionStorage.removeItem(amendmentKey(repoId));
      } else {
        sessionStorage.setItem(amendmentKey(repoId), JSON.stringify(next));
      }
      state.set(amendmentName, next);
    },
    [repoId, state],
  );
  return [useStateValue(state, amendmentName, stored), change];
}
