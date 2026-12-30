import { useCallback, useEffect, useMemo, useSyncExternalStore } from 'react';
import type { Amendment } from '../api/commitDraft';
import { useRepositoryStates } from '../app/useRepositoryState';
import { commitDraftOf } from './commitDraftKeeper';

function useKeeper(repoId: string) {
  return commitDraftOf(useRepositoryStates().of(repoId), repoId);
}

/** Reads the message saved before this page, and tells when it is there. */
export function useSavedCommitDraft(repoId: string, enabled: boolean): boolean {
  const keeper = useKeeper(repoId);
  useEffect(() => {
    if (enabled) {
      void keeper.load();
    }
  }, [keeper, enabled]);
  return useSyncExternalStore(keeper.subscribe, keeper.isLoaded);
}

/** The commit message being written, null while there is none. It is kept per repository, also for the next start. */
export function useCommitDraft(repoId: string) {
  const keeper = useKeeper(repoId);
  const draft = useSyncExternalStore(keeper.subscribe, keeper.get).message;

  const change = useCallback(
    (text: string) => {
      keeper.change({ message: text === '' ? null : text });
    },
    [keeper],
  );

  /** Puts a message back into the box, in front of what the user wrote meanwhile. */
  const restore = useCallback(
    (message: string) => {
      const current = keeper.get().message?.trim() ?? '';
      change(current === '' || current === message ? message : `${message}\n\n${current}`);
    },
    [change, keeper],
  );

  /** Writes `text` into the box unless the user has written something. */
  const fill = useCallback(
    (text: string) => {
      if ((keeper.get().message ?? '').trim() === '') {
        change(text);
      }
    },
    [change, keeper],
  );

  /** Changes the draft unless it is no longer `expected`: the user went on writing meanwhile. */
  const replace = useCallback(
    (expected: string | null, text: string) => {
      if (keeper.get().message === expected) {
        change(text);
      }
    },
    [change, keeper],
  );

  return useMemo(() => ({ draft, change, fill, replace, restore }), [draft, change, fill, replace, restore]);
}

/** What the user chose to amend, or null. It is kept like the draft, which may hold the message of that commit. */
export function useAmendment(repoId: string): [Amendment | null, (next: Amendment | null) => void] {
  const keeper = useKeeper(repoId);
  const change = useCallback(
    (next: Amendment | null) => {
      keeper.change({ amendment: next });
    },
    [keeper],
  );
  return [useSyncExternalStore(keeper.subscribe, keeper.get).amendment, change];
}
