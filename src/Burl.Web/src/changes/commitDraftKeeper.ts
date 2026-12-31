import { fetchCommitDraft, saveCommitDraft, type CommitDraft } from '../api/commitDraft';
import type { RepositoryState } from '../app/repositoryStates';

const saveDelayMs = 300;
const none: CommitDraft = { message: null, amendment: null };

function isEmpty(draft: CommitDraft): boolean {
  return draft.message === null && draft.amendment === null;
}

/** Why the message being written may not be there at the next start. */
export interface DraftFailure {
  kind: 'read' | 'save';
  error: Error;
}

function toError(reason: unknown): Error {
  return reason instanceof Error ? reason : new Error(String(reason));
}

/**
 * The commit message being written in a repository and the commit it amends. The server keeps it for the next start and
 * for a reload; the page keeps only what is not saved yet. It is saved shortly after a change, one save after the
 * other, so the last one wins; a failed save is tried again with the next change.
 */
export class CommitDraftKeeper {
  private value: CommitDraft | undefined;
  private saved: CommitDraft | undefined;
  private loading: Promise<void> | undefined;
  private saving: Promise<void> = Promise.resolve();
  private failure: DraftFailure | null = null;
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

  /** What was saved before is there, or there is nothing. */
  isLoaded = (): boolean => this.value !== undefined;

  getFailure = (): DraftFailure | null => this.failure;

  /** Reads what was saved, once; what is written meanwhile stays. After a failure it can be called again. */
  load(): Promise<void> {
    this.loading ??= this.isLoaded() ? Promise.resolve() : this.read();
    return this.loading;
  }

  /** Begins a new message, although what was saved before could not be read. The next save replaces that. */
  startNew(): void {
    if (this.value === undefined) {
      this.value = none;
      this.failure = null;
      this.notify();
    }
  }

  change(part: Partial<CommitDraft>): void {
    const current = this.get();
    const next = { ...current, ...part };
    if (next.message === current.message && next.amendment === current.amendment) {
      return;
    }
    this.value = next;
    sessionStorage.setItem(this.storageKey, JSON.stringify(next));
    this.notify();
    if (isEmpty(next)) {
      void this.save();
    } else {
      this.saveSoon();
    }
  }

  /** Saves the last change now. */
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
        if (draft === this.value) {
          sessionStorage.removeItem(this.storageKey);
        }
        this.fail(null);
      } catch (reason) {
        this.fail({ kind: 'save', error: toError(reason) });
      }
    });
    return this.saving;
  }

  /** Saves the last change before the repository is closed; the page forgets it then. */
  async saveToClose(): Promise<void> {
    await this.save();
    if (this.failure?.kind === 'save' && !isEmpty(this.get())) {
      throw new Error(
        `The commit message being written could not be saved, so the tab stays open: ${this.failure.error.message} To close the tab, commit the message or clear it.`,
      );
    }
  }

  private saveSoon(): void {
    clearTimeout(this.timer);
    this.timer = setTimeout(() => {
      void this.save();
    }, saveDelayMs);
  }

  private async read(): Promise<void> {
    try {
      const draft = await fetchCommitDraft(this.repoId);
      if (this.value === undefined) {
        this.saved = draft;
        this.value = draft;
        this.failure = null;
        this.notify();
      }
    } catch (reason) {
      this.loading = undefined;
      if (this.value === undefined) {
        this.fail({ kind: 'read', error: toError(reason) });
      }
    }
  }

  private fail(failure: DraftFailure | null): void {
    if (failure !== this.failure) {
      this.failure = failure;
      this.notify();
    }
  }

  private notify(): void {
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
