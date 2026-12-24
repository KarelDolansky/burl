import { QueryClient, type Query } from '@tanstack/react-query';
import { changesWithEvents } from './events';
import { ApiError } from './problem';
import { trackReads } from './reads';
import { hasUnreportedChanges } from './unreportedChanges';

const maxRetries = 2;

/** An answer of the host is final, also when it is a failure; only a request that got no answer is sent again. */
export function shouldRetry(failureCount: number, error: Error): boolean {
  return !(error instanceof ApiError) && failureCount < maxRetries;
}

/**
 * The host runs on this computer, so requests do not wait until the computer is online. What an event announces is not
 * read again before that event; everything else is read again when a view or the window is shown again.
 */
export function createQueryClient(): QueryClient {
  const queryClient = new QueryClient({
    defaultOptions: {
      queries: { retry: shouldRetry, networkMode: 'always' },
      mutations: { networkMode: 'always' },
    },
  });
  trackReads(queryClient);
  queryClient.setQueryDefaults(['repo'], {
    staleTime: (query: Query) =>
      changesWithEvents(query.queryKey) && !hasUnreportedChanges(queryClient, String(query.queryKey[1]))
        ? Infinity
        : 0,
  });
  return queryClient;
}
