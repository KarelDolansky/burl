import { PathIndex, type PathSearchResult } from '../quickOpen/pathIndex';
import type { PathSearch } from '../quickOpen/pathSearch';

/** {@link PathSearch} on the calling thread: jsdom has no workers. Counts the path lists it was given. */
export class InlinePathSearch implements PathSearch {
  private readonly index = new PathIndex();
  private current: readonly string[] | null = null;
  pathLists = 0;
  disposed = false;

  setPaths(paths: readonly string[]): void {
    if (paths !== this.current) {
      this.current = paths;
      this.pathLists++;
      this.index.replace(paths);
    }
  }

  search(query: string, limit: number): Promise<PathSearchResult> {
    return Promise.resolve(this.index.search(query, limit));
  }

  dispose(): void {
    this.disposed = true;
  }
}
