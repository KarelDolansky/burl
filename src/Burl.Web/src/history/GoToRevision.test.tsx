import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { createMemoryRouter, RouterProvider, useLocation } from 'react-router';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { GitRef, LogPage } from '../api/history';
import { KeyboardProvider } from '../keyboard/KeyboardProvider';
import { noOverrides } from '../keyboard/keymap';
import { json, mockApi } from '../test/mockApi';
import { testTip } from '../test/refs';
import { GoToRevision } from './GoToRevision';

const repoId = '00000000000000aa';
const topic = 'b'.repeat(40);

const refs: GitRef[] = [
  {
    kind: 'Branch',
    name: 'feature/login',
    fullName: 'refs/heads/feature/login',
    commit: topic,
    isHead: false,
    tip: testTip,
    upstream: null,
  },
];

const emptyLog: LogPage = { commits: [], hasMore: false, suggestCommitGraph: false, graph: null };

function LocationProbe() {
  const current = useLocation();
  return <span data-testid="location">{current.pathname + current.search}</span>;
}

describe('GoToRevision', () => {
  afterEach(() => {
    cleanup();
    vi.unstubAllGlobals();
  });

  it('shows the history from the chosen branch with its last commit selected', async () => {
    mockApi({
      [`GET /api/repos/${repoId}/refs`]: () => json({ refs, unreadable: [] }),
      [`GET /api/repos/${repoId}/log`]: () => json(emptyLog),
    });
    const router = createMemoryRouter(
      [
        {
          path: '/repo/:repoId/*',
          element: (
            <>
              <GoToRevision repoId={repoId} />
              <LocationProbe />
            </>
          ),
        },
      ],
      { initialEntries: [`/repo/${repoId}/changes`] },
    );
    render(
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
        <KeyboardProvider overrides={{ ...noOverrides, 'history.goTo': ['Ctrl+G'] }}>
          <RouterProvider router={router} />
        </KeyboardProvider>
      </QueryClientProvider>,
    );

    fireEvent.keyDown(window, { key: 'g', code: 'KeyG', ctrlKey: true });
    const dialog = screen.getByRole('dialog', { name: 'Go to a branch, tag or commit' });
    const branch = await within(dialog).findByRole('option', { name: /feature\/login/ });
    fireEvent.click(branch);

    await waitFor(() => {
      expect(screen.getByTestId('location').textContent).toBe(
        `/repo/${repoId}/history?ref=feature%2Flogin&commit=${topic}`,
      );
    });
    expect(screen.queryByRole('dialog')).toBeNull();
  });
});
