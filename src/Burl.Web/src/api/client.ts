import createClient from 'openapi-fetch';
import type { paths } from './schema';

/**
 * Typed client for the local Burl API. The session cookie authenticates every same-origin request.
 * `fetch` is looked up per request (not captured at creation), so tests can stub the global.
 */
export const api = createClient<paths>({
  baseUrl: window.location.origin,
  credentials: 'same-origin',
  fetch: (request) => globalThis.fetch(request),
});
