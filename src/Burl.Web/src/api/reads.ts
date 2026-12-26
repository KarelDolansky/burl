import type { Query, QueryClient } from '@tanstack/react-query';

interface Reads {
  /** Start of the fetch that is running, or was the last one to run. */
  started: number;
  /** Start of the fetch whose answer the query holds; for a paged history of its oldest page. */
  answered: number;
}

/** The reads of each query, in moments of `performance.now()`: a clock that is never set back. */
const reads = new WeakMap<WeakKey, Reads>();

function readsOf(query: WeakKey): Reads {
  let known = reads.get(query);
  if (known === undefined) {
    known = { started: -Infinity, answered: -Infinity };
    reads.set(query, known);
  }
  return known;
}

/** Remembers when the answer of every query was asked for. A query asked for after a change has seen it. */
export function trackReads(queryClient: QueryClient): void {
  queryClient.getQueryCache().subscribe((event) => {
    if (event.type !== 'updated') {
      return;
    }
    const known = readsOf(event.query);
    if (event.action.type === 'fetch') {
      const addsPage = event.action.meta?.fetchMore !== undefined;
      known.started = addsPage ? known.answered : performance.now();
    } else if (event.action.type === 'success' && event.action.manual !== true) {
      known.answered = known.started;
    }
  });
}

/** Notes that the running fetch of a query is replaced by a new one, which the cache does not report. */
export function noteRestart(query: Query): void {
  readsOf(query).started = performance.now();
}

/** When the answer that the query holds was asked for; before every other moment when it holds none. */
export function askedAt(query: Query): number {
  return readsOf(query).answered;
}

/** Whether the query holds an answer that was asked for after `moment`. */
export function answeredAfter(query: Query, moment: number): boolean {
  return askedAt(query) > moment;
}
