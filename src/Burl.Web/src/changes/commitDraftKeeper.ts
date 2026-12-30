import { fetchCommitDraft, saveCommitDraft, type CommitDraft } from '../api/commitDraft';
import type { RepositoryState } from '../app/repositoryStates';

const saveDelayMs = 300;
const none: CommitDraft = { message: null, amendment: null };

function isEmpty(draft: CommitDraft): boolean {
  return draft.message === null && draft.amendment === null;
}

/**
 * The commit message being written in a repository and the commit it amends. The page keeps it for a reload, and the
 * server for the next start. It is saved shortly after a change, one save after the other, so the last one wins; a
 * failed save is tried again with the next change.
 */
export class CommitDraftKeeper {
  private value: CommitDraft | undefined;
  private saved: CommitDraft | undefined;
  private loading: Promise<void> | undefined;
  private saving: Promise<void> = Promise.resolve();
  private timer: ReturnType<typeof setTimeout> | undefined;
  private readonly storageKey: string;
  private readonly listeners = new Set<() => void>();

  constructor(private readonly repoId: string) {
    this.storageKey = `burl.commit-draft.${repoId}`;
    const stored = sessionStorage.getItem(this.storageKey);
    if (stored !== null) {
      this.value = JSON.parse(stored) as CommitDraft;
      this.saveSoon();
    }
  }

  subscribe = (listener: () => void): (() => void) => {
    this.listeners.add(listener);
    return () => {
      this.listeners.delete(listener);
    };
  };

  get = (): CommitDraft => this.value ?? none;

  /** What was saved before this page is there, or there is nothing. */
  isLoaded = (): boolean => this.value !== undefined;

  /** Reads what was saved, once; what is written meanwhile stays. */
  load(): Promise<void> {
    this.loading ??= this.isLoaded()
      ? Promise.resolve()
      : fetchCommitDraft(this.repoId)
          .catch(() => none)
          .then((draft) => {
            if (this.value === undefined) {
              this.saved = draft;
              this.show(draft);
            }
          });
    return this.loading;
  }

  change(part: Partial<CommitDraft>): void {
    const current = this.get();
    const next = { ...current, ...part };
    if (next.message === current.message && next.amendment === current.amendment) {
      return;
    }
    this.show(next);
    if (isEmpty(next)) {
      void this.save();
    } else {
      this.saveSoon();
    }
  }

  /** Saves the last change now, for example before the repository is closed. */
  save(): Promise<void> {
    clearTimeout(this.timer);
    this.saving = this.saving.then(async () => {
      const draft = this.value;
      if (draft === undefined || draft === this.saved) {
        return;
      }
      try {
        await saveCommitDraft(this.repoId, draft);
        this.saved = draft;
      } catch {
        // The next change saves it.
      }
    });
    return this.saving;
  }

  private saveSoon(): void {
    clearTimeout(this.timer);
    this.timer = setTimeout(() => {
      void this.save();
    }, saveDelayMs);
  }

  private show(draft: CommitDraft): void {
    this.value = draft;
    sessionStorage.setItem(this.storageKey, JSON.stringify(draft));
    for (const listener of this.listeners) {
      listener();
    }
  }
}

const keepers = new WeakMap<RepositoryState, CommitDraftKeeper>();

/** The keeper of an open repository, which lives as long as the state of the repository. */
export function commitDraftOf(state: RepositoryState, repoId: string): CommitDraftKeeper {
  let keeper = keepers.get(state);
  if (keeper === undefined) {
    keeper = new CommitDraftKeeper(repoId);
    keepers.set(state, keeper);
  }
  return keeper;
}
