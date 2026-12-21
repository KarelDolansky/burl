import { createContext } from 'react';
import type { PathSearchResult } from './pathIndex';
import type { PathSearchRequest, PathSearchResponse } from './pathSearchProtocol';
import PathSearchWorker from './pathSearch.worker?worker';

/** Fuzzy search over a repository's tracked paths, off the UI thread. */
export interface PathSearch {
  /** Replaces the searched paths; later searches see them. The same list again changes nothing. */
  setPaths(paths: readonly string[]): void;
  search(query: string, limit: number): Promise<PathSearchResult>;
  dispose(): void;
}

/** {@link PathSearch} in a Web Worker (plan 4.10), so typing never waits for the matching. */
export class WorkerPathSearch implements PathSearch {
  private readonly worker = new PathSearchWorker();
  private readonly pending = new Map<number, (result: PathSearchResult) => void>();
  private nextId = 0;
  private paths: readonly string[] | null = null;

  constructor() {
    this.worker.addEventListener('message', (event: MessageEvent<PathSearchResponse>) => {
      const resolve = this.pending.get(event.data.id);
      this.pending.delete(event.data.id);
      resolve?.(event.data.result);
    });
  }

  setPaths(paths: readonly string[]): void {
    if (paths === this.paths) {
      return;
    }
    this.paths = paths;
    this.post({ type: 'paths', paths });
  }

  search(query: string, limit: number): Promise<PathSearchResult> {
    const id = this.nextId++;
    return new Promise((resolve) => {
      this.pending.set(id, resolve);
      this.post({ type: 'search', id, query, limit });
    });
  }

  dispose(): void {
    this.worker.terminate();
    this.pending.clear();
  }

  private post(request: PathSearchRequest): void {
    this.worker.postMessage(request);
  }
}

/** Creates the path search of a repository tab; tests replace it with one on the UI thread. */
export const PathSearchContext = createContext<() => PathSearch>(() => new WorkerPathSearch());
