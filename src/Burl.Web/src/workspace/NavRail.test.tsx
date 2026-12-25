import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { createRef } from 'react';
import { createMemoryRouter, RouterProvider, type RouteObject } from 'react-router';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { RepositoryStatesProvider } from '../app/RepositoryStatesProvider';
import { json, mockApi } from '../test/mockApi';
import { NavRail } from './NavRail';

const repoId = '00000000000000aa';

function renderRail(entry = 'changes') {
  const route: RouteObject = {
    path: '/repo/:repoId/*',
    element: <NavRail repoId={repoId} main={createRef()} />,
  };
  const router = createMemoryRouter([route], { initialEntries: [`/repo/${repoId}/${entry}`] });
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <RepositoryStatesProvider>
        <RouterProvider router={router} />
      </RepositoryStatesProvider>
    </QueryClientProvider>,
  );
  return () => `${router.state.location.pathname}${router.state.location.search}`;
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

  it('brings a view back as it was left, and clears it when it is open', async () => {
    mockApi({ [`GET /api/repos/${repoId}/github`]: () => json({ repository: null }) });
    const location = renderRail('history?text=fix&commit=abc');

    fireEvent.click(await screen.findByRole('link', { name: 'Changes' }));
    expect(location()).toBe(`/repo/${repoId}/changes`);

    fireEvent.click(screen.getByRole('link', { name: 'History' }));
    expect(location()).toBe(`/repo/${repoId}/history?text=fix&commit=abc`);

    fireEvent.click(screen.getByRole('link', { name: 'History' }));
    expect(location()).toBe(`/repo/${repoId}/history`);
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
