import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { createMemoryRouter, RouterProvider, useLocation } from 'react-router';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { RepositoryStatus } from '../api/repositories';
import { json, mockApi } from '../test/mockApi';
import { StatusStrip } from './StatusStrip';

const repoId = '00000000000000aa';

const status: RepositoryStatus = {
  branch: {
    commit: 'a'.repeat(40),
    head: 'local-search',
    upstream: 'origin/feature/search',
    ahead: 0,
    behind: 0,
    isDetached: false,
    isUnborn: false,
    isUpstreamGone: false,
  },
  operation: null,
  leftStash: null,
  changes: { staged: 0, unstaged: 0, untracked: 0, conflicted: 0 },
  entries: [],
};

function LocationProbe() {
  const current = useLocation();
  return <span data-testid="location">{`${current.pathname}${current.search}`}</span>;
}

function renderStrip() {
  const router = createMemoryRouter(
    [
      { path: '/repo/:repoId/changes', element: <StatusStrip repoId={repoId} /> },
      { path: '/repo/:repoId/pull-requests', element: <LocationProbe /> },
    ],
    { initialEntries: [`/repo/${repoId}/changes`] },
  );
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <RouterProvider router={router} />
    </QueryClientProvider>,
  );
}

describe('StatusStrip', () => {
  afterEach(() => {
    cleanup();
    vi.unstubAllGlobals();
  });

  it('shows the pull request of the branch on GitHub and opens it', async () => {
    const calls = mockApi({
      [`GET /api/repos/${repoId}/status`]: () => json(status),
      [`GET /api/repos/${repoId}/github`]: () =>
        json({
          repository: {
            remote: 'origin',
            owner: 'example-org',
            name: 'app',
            url: 'https://github.com/example-org/app',
          },
        }),
      [`GET /api/repos/${repoId}/github/branch-pull-request`]: () =>
        json({
          pullRequest: {
            number: 7,
            title: 'Add search',
            state: 'Open',
            isDraft: false,
            author: 'bob-example',
            headBranch: 'feature/search',
            headCommit: 'a'.repeat(40),
            baseBranch: 'main',
            baseCommit: 'b'.repeat(40),
            fromFork: false,
            updatedAt: '2026-03-01T12:00:00Z',
            reviewDecision: null,
            checks: 'Success',
            url: 'https://github.com/example-org/app/pull/7',
            comparable: true,
          },
        }),
    });
    renderStrip();

    const chip = await screen.findByRole('button', { name: /#7 open/ });
    expect(chip.title).toBe('Pull request #7: Add search (open)');
    expect(calls).toContain(`GET /api/repos/${repoId}/github/branch-pull-request?branch=feature%2Fsearch`);
    fireEvent.click(chip);

    await waitFor(() => {
      expect(screen.getByTestId('location').textContent).toBe(`/repo/${repoId}/pull-requests?number=7`);
    });
  });

  it.each([
    { changes: { staged: 0, unstaged: 0, untracked: 0, conflicted: 0 }, shown: ['✓ clean'] },
    { changes: { staged: 1, unstaged: 0, untracked: 0, conflicted: 0 }, shown: ['1 change'] },
    { changes: { staged: 1, unstaged: 2, untracked: 3, conflicted: 0 }, shown: ['6 changes'] },
    { changes: { staged: 0, unstaged: 0, untracked: 0, conflicted: 1 }, shown: ['1 conflict'] },
    { changes: { staged: 1, unstaged: 1, untracked: 0, conflicted: 2 }, shown: ['2 conflicts', '2 changes'] },
  ])('counts conflicts apart from other changes: $shown', async ({ changes, shown }) => {
    mockApi({
      [`GET /api/repos/${repoId}/status`]: () => json({ ...status, changes }),
      [`GET /api/repos/${repoId}/github`]: () => json({ repository: null }),
    });
    renderStrip();

    const counts = await screen.findAllByText(/clean|change|conflict/);
    expect(counts.map((count) => count.textContent)).toEqual(shown);
  });

  it('asks nothing of GitHub for a repository that is not there', async () => {
    const calls = mockApi({
      [`GET /api/repos/${repoId}/status`]: () => json(status),
      [`GET /api/repos/${repoId}/github`]: () => json({ repository: null }),
    });
    renderStrip();

    expect(await screen.findByText('local-search')).toBeTruthy();
    await waitFor(() => {
      expect(calls).toContain(`GET /api/repos/${repoId}/github`);
    });
    expect(calls.some((call) => call.includes('branch-pull-request'))).toBe(false);
    expect(screen.queryByRole('button', { name: /#\d+/ })).toBeNull();
  });
});
