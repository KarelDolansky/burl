/** Named values of one open repository. Values are replaced, never changed, so they work as React snapshots. */
export class RepositoryState {
  private readonly values = new Map<string, unknown>();
  private readonly listeners = new Set<() => void>();

  subscribe = (listener: () => void): (() => void) => {
    this.listeners.add(listener);
    return () => {
      this.listeners.delete(listener);
    };
  };

  /** The value under `name`, or `initial` when none was set. A name always has values of one type. */
  get<T>(name: string, initial: T): T {
    return this.values.has(name) ? (this.values.get(name) as T) : initial;
  }

  set(name: string, value: unknown): void {
    if (this.values.has(name) && Object.is(this.values.get(name), value)) {
      return;
    }
    this.values.set(name, value);
    for (const listener of this.listeners) {
      listener();
    }
  }
}

/**
 * State of open repositories that outlives the views showing it: a running write, its result or the question it left.
 * A write keeps the state of its own repository, so one that ends while another tab is shown reports to its own tab,
 * and one that ends after its tab was closed reports nowhere.
 */
export class RepositoryStates {
  private readonly states = new Map<string, RepositoryState>();

  of(repoId: string): RepositoryState {
    let state = this.states.get(repoId);
    if (state === undefined) {
      state = new RepositoryState();
      this.states.set(repoId, state);
    }
    return state;
  }

  /** Drops the state of a closed repository; opened again, it starts with a new one. */
  forget(repoId: string): void {
    this.states.delete(repoId);
  }
}
