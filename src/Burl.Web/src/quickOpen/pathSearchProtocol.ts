import type { PathSearchResult } from './pathIndex';

/** Messages to the quick-open worker, handled in the order they are posted. */
export type PathSearchRequest =
  { type: 'paths'; paths: readonly string[] } | { type: 'search'; id: number; query: string; limit: number };

/** The worker's answer to the search request with the same id. */
export interface PathSearchResponse {
  id: number;
  result: PathSearchResult;
}
