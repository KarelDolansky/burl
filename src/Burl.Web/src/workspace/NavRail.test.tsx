import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, render, screen, waitFor } from '@testing-library/react';
import { createRef } from 'react';
import { createMemoryRouter, RouterProvider } from 'react-router';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { json, mockApi } from '../test/mockApi';
import { NavRail } from './NavRail';

const repoId = '00000000000000aa';

function renderRail() {
  const router = createMemoryRouter(
    [{ path: '/repo/:repoId/changes', element: <NavRail repoId={repoId} main={createRef()} /> }],
    {
      initialEntries: [`/repo/${repoId}/changes`],
    },
  );
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <RouterProvider router={router} />
    </QueryClientProvider>,
  );
}

describe('NavRail', () => {
  afterEach(() => {
    cleanup();
    vi.unstubAllGlobals();
  });

  it('offers pull requests for a repository on GitHub', async () => {
    mockApi({
      [`GET /api/repos/${repoId}/github`]: () =>
        json({
          repository: {
            remote: 'origin',
            owner: 'example-org',
            name: 'app',
            url: 'https://github.com/example-org/app',
          },
        }),
    });
    renderRail();

    const link = await screen.findByRole('link', { name: 'Pull requests' });
    expect(link.getAttribute('href')).toBe(`/repo/${repoId}/pull-requests`);
  });

  it('leaves pull requests out elsewhere', async () => {
    const calls = mockApi({ [`GET /api/repos/${repoId}/github`]: () => json({ repository: null }) });
    renderRail();

    expect(await screen.findByRole('link', { name: 'Compare' })).toBeTruthy();
    await waitFor(() => {
      expect(calls).toContain(`GET /api/repos/${repoId}/github`);
    });
    expect(screen.queryByRole('link', { name: 'Pull requests' })).toBeNull();
  });
});
