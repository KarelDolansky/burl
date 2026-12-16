import { vi } from 'vitest';

export type Handler = (request: Request, url: URL) => Response | Promise<Response>;

export function json(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
}

export function problem(
  status: number,
  type: string,
  detail: string,
  extensions: Record<string, unknown> = {},
): Response {
  return new Response(
    JSON.stringify({
      type: `https://burl.local/problems/${type}`,
      title: type,
      status,
      detail,
      ...extensions,
    }),
    { status, headers: { 'Content-Type': 'application/problem+json' } },
  );
}

/**
 * Stubs `fetch` with handlers keyed by `METHOD /path` (no query). Unknown requests fail the test with 501.
 * Returns the list of requests made, as `METHOD /path?query`.
 */
export function mockApi(handlers: Record<string, Handler>): string[] {
  const calls: string[] = [];
  vi.stubGlobal(
    'fetch',
    vi.fn(async (request: Request) => {
      const url = new URL(request.url);
      calls.push(`${request.method} ${url.pathname}${url.search}`);
      const handler = handlers[`${request.method} ${url.pathname}`];
      return handler === undefined
        ? new Response(`No handler for ${request.method} ${url.pathname}`, { status: 501 })
        : handler(request, url);
    }),
  );
  return calls;
}
