import { QueryClient } from '@tanstack/react-query';
import { ApiError } from './problem';

const maxRetries = 2;

/** An answer of the host is final, also when it is a failure; only a request that got no answer is sent again. */
export function shouldRetry(failureCount: number, error: Error): boolean {
  return !(error instanceof ApiError) && failureCount < maxRetries;
}

/** The host runs on this computer, so requests do not wait until the computer is online. */
export function createQueryClient(): QueryClient {
  return new QueryClient({
    defaultOptions: {
      queries: { retry: shouldRetry, networkMode: 'always' },
      mutations: { networkMode: 'always' },
    },
  });
}
