import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, render, screen } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { App } from './App';

function renderApp() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <App />
    </QueryClientProvider>,
  );
}

function jsonResponse(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
}

describe('App', () => {
  afterEach(() => {
    cleanup();
    vi.unstubAllGlobals();
  });

  it('shows the version and reports ready to the host', async () => {
    const fetchMock = vi.fn((request: Request) =>
      Promise.resolve(
        request.url.endsWith('/api/app/info')
          ? jsonResponse({ version: '1.2.3' })
          : new Response(null, { status: 204 }),
      ),
    );
    vi.stubGlobal('fetch', fetchMock);

    renderApp();

    expect(await screen.findByText('Version 1.2.3')).toBeDefined();
    await vi.waitFor(() => {
      const urls = fetchMock.mock.calls.map(
        ([request]) => `${request.method} ${new URL(request.url).pathname}`,
      );
      expect(urls).toContain('POST /api/app/ready');
    });
  });

  it('shows an error when the host is unreachable', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn(() => Promise.resolve(new Response(null, { status: 401 }))),
    );

    renderApp();

    expect((await screen.findByRole('alert')).textContent).toContain('HTTP 401');
  });
});
