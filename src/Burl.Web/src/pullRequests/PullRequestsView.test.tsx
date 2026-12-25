import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { createMemoryRouter, RouterProvider, useLocation } from 'react-router';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { PullRequestDetail, PullRequestSummary } from '../api/github';
import { json, mockApi, problem, type Handler } from '../test/mockApi';
import { PullRequestsView } from './PullRequestsView';

const repoId = '00000000000000aa';
const head = 'a'.repeat(40);
const base = 'b'.repeat(40);

function pullRequest(number: number, overrides: Partial<PullRequestSummary> = {}): PullRequestSummary {
  return {
    number,
    title: `Change ${String(number)}`,
    state: 'Open',
    isDraft: false,
    author: 'bob-example',
    headBranch: `topic-${String(number)}`,
    headCommit: head,
    baseBranch: 'main',
    baseCommit: base,
    fromFork: false,
    updatedAt: '2026-03-01T12:00:00Z',
    reviewDecision: null,
    checks: null,
    url: `https://github.com/example-org/app/pull/${String(number)}`,
    comparable: true,
    ...overrides,
  };
}

const detail: PullRequestDetail = {
  pullRequest: pullRequest(7, { checks: 'Failure', reviewDecision: 'ChangesRequested' }),
  reviews: [
    { author: 'carol-example', state: 'ChangesRequested' },
    { author: null, state: 'Approved' },
  ],
  checks: [
    { name: 'build', state: 'Failure', url: 'https://github.com/example-org/app/actions/runs/20' },
    { name: 'ci/external', state: 'Pending', url: null },
  ],
};

function handlers(overrides: Record<string, Handler> = {}): Record<string, Handler> {
  return {
    [`GET /api/repos/${repoId}/github`]: () =>
      json({
        repository: {
          remote: 'origin',
          owner: 'example-org',
          name: 'app',
          url: 'https://github.com/example-org/app',
        },
      }),
    [`GET /api/repos/${repoId}/github/pull-requests`]: () =>
      json({
        pullRequests: [
          pullRequest(7, { checks: 'Failure' }),
          pullRequest(8, { isDraft: true, comparable: false, fromFork: true }),
        ],
        total: 2,
      }),
    [`GET /api/repos/${repoId}/github/pull-requests/7`]: () => json(detail),
    [`GET /api/repos/${repoId}/github/pull-requests/8`]: () =>
      json({
        pullRequest: pullRequest(8, { isDraft: true, comparable: false, fromFork: true }),
        reviews: [],
        checks: [],
      }),
    ...overrides,
  };
}

function LocationProbe() {
  const current = useLocation();
  return <span data-testid="location">{`${current.pathname}${current.search}`}</span>;
}

function renderView(search = '') {
  const router = createMemoryRouter(
    [
      {
        path: '/repo/:repoId/pull-requests',
        element: (
          <>
            <PullRequestsView />
            <LocationProbe />
          </>
        ),
      },
      { path: '/repo/:repoId/compare', element: <LocationProbe /> },
      { path: '/settings', element: <LocationProbe /> },
    ],
    { initialEntries: [`/repo/${repoId}/pull-requests${search}`] },
  );
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <RouterProvider router={router} />
    </QueryClientProvider>,
  );
}

function location(): string {
  return screen.getByTestId('location').textContent;
}

describe('PullRequestsView', () => {
  afterEach(() => {
    cleanup();
    vi.unstubAllGlobals();
  });

  it('lists the open pull requests and shows the reviews and checks of the selected one', async () => {
    const opened: string[] = [];
    mockApi(
      handlers({
        'POST /api/app/open-web-page': async (request) => {
          opened.push(((await request.json()) as { url: string }).url);
          return new Response(null, { status: 204 });
        },
      }),
    );
    renderView();

    const list = await screen.findByRole('listbox', { name: 'Pull requests' });
    expect(
      within(list)
        .getAllByRole('option')
        .map((option) => option.getAttribute('aria-label')),
    ).toEqual(['#7 Change 7', '#8 Change 8']);
    expect(within(list).getByRole('img', { name: 'Checks failed' })).toBeTruthy();
    fireEvent.click(within(list).getByRole('option', { name: '#7 Change 7' }));

    const pane = await screen.findByRole('region', { name: 'Pull request' });
    expect(await within(pane).findByText('carol-example requested changes')).toBeTruthy();
    expect(within(pane).getByText('A former user approved')).toBeTruthy();
    expect(within(pane).getByText('Changes requested')).toBeTruthy();
    expect(within(pane).getByText('ci/external')).toBeTruthy();
    fireEvent.click(within(pane).getByRole('button', { name: 'build' }));
    fireEvent.click(within(pane).getByRole('button', { name: 'Open on GitHub' }));
    await waitFor(() => {
      expect(opened).toEqual([
        'https://github.com/example-org/app/actions/runs/20',
        'https://github.com/example-org/app/pull/7',
      ]);
    });
    expect(location()).toContain('number=7');

    fireEvent.click(within(pane).getByRole('button', { name: 'Compare' }));
    await waitFor(() => {
      expect(location()).toBe(`/repo/${repoId}/compare?a=${base}&b=${head}&mode=three-dot`);
    });
  });

  it('cannot compare a pull request whose commits are not here', async () => {
    mockApi(handlers());
    renderView('?number=8');

    const pane = await screen.findByRole('region', { name: 'Pull request' });

    expect(await within(pane).findByText(/from a fork/)).toBeTruthy();
    const compare = within(pane).getByRole('button', { name: 'Compare' });
    expect((compare as HTMLButtonElement).disabled).toBe(true);
    expect(compare.title).toBe('The commits of the pull request are in a fork, which a fetch does not read');
    expect(await within(pane).findByText('No reviews yet.')).toBeTruthy();
  });

  it('shows a pull request that is not open any more', async () => {
    mockApi(
      handlers({
        [`GET /api/repos/${repoId}/github/pull-requests/5`]: () =>
          json({ pullRequest: pullRequest(5, { state: 'Merged' }), reviews: [], checks: [] }),
      }),
    );
    renderView('?number=5');

    const pane = await screen.findByRole('region', { name: 'Pull request' });

    expect(await within(pane).findByRole('heading', { name: 'Change 5' })).toBeTruthy();
    expect(within(pane).getByText('Merged')).toBeTruthy();
    expect(within(pane).getByText(/bob-example got merged/)).toBeTruthy();
  });

  it('says when the pull request does not exist', async () => {
    mockApi(
      handlers({
        [`GET /api/repos/${repoId}/github/pull-requests/99`]: () =>
          problem(404, 'github-issue-not-found', '#99 does not exist.'),
      }),
    );
    renderView('?number=99');

    const pane = await screen.findByRole('region', { name: 'Pull request' });

    expect(await within(pane).findByText(/#99 does not exist\./)).toBeTruthy();
  });

  it('says how many pull requests are open when the list does not hold all of them', async () => {
    mockApi(
      handlers({
        [`GET /api/repos/${repoId}/github/pull-requests`]: () =>
          json({ pullRequests: [pullRequest(7), pullRequest(8)], total: 120 }),
      }),
    );
    renderView();

    expect(await screen.findByText('2 of 120 open')).toBeTruthy();
  });

  it('asks again for the list and the selected pull request', async () => {
    const calls = mockApi(handlers());
    renderView('?number=7');
    const pane = await screen.findByRole('region', { name: 'Pull request' });
    await within(pane).findByText('carol-example requested changes');
    calls.length = 0;

    fireEvent.click(screen.getByRole('button', { name: 'Refresh' }));

    await waitFor(() => {
      expect(calls).toEqual(
        expect.arrayContaining([
          `GET /api/repos/${repoId}/github/pull-requests`,
          `GET /api/repos/${repoId}/github/pull-requests/7`,
        ]),
      );
    });
  });

  it('moves the selection with the keyboard', async () => {
    mockApi(handlers());
    renderView('?number=7');
    const list = await screen.findByRole('listbox', { name: 'Pull requests' });

    fireEvent.keyDown(list, { key: 'ArrowDown' });

    await waitFor(() => {
      expect(location()).toContain('number=8');
    });
  });

  it('leads to the settings without a sign-in', async () => {
    mockApi(
      handlers({
        [`GET /api/repos/${repoId}/github/pull-requests`]: () =>
          problem(409, 'github-not-signed-in', 'Burl is not signed in to GitHub.'),
      }),
    );
    renderView();

    fireEvent.click(await screen.findByRole('button', { name: 'Open the settings' }));

    await waitFor(() => {
      expect(location()).toBe('/settings');
    });
  });

  it('says until when the rate limit holds', async () => {
    mockApi(
      handlers({
        [`GET /api/repos/${repoId}/github/pull-requests`]: () =>
          problem(429, 'github-rate-limited', 'Rate limit reached.', { until: '2026-03-02T10:00:00Z' }),
      }),
    );
    renderView();

    expect(await screen.findByText(/GitHub's rate limit is reached until/)).toBeTruthy();
  });

  it('says when no remote is on GitHub', async () => {
    mockApi(
      handlers({
        [`GET /api/repos/${repoId}/github/pull-requests`]: () =>
          problem(404, 'no-github-repository', 'No remote of the repository points to github.com.'),
      }),
    );
    renderView();

    expect(await screen.findByText('No remote of this repository points to github.com.')).toBeTruthy();
  });
});
