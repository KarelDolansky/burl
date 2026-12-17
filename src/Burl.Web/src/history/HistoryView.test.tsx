import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { createMemoryRouter, RouterProvider, useLocation } from 'react-router';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { CommitDetail, CommitSummary, GitRef, LogPage } from '../api/history';
import { json, mockApi, type Handler } from '../test/mockApi';
import { HistoryView } from './HistoryView';

const repoId = '00000000000000aa';
const id = (n: number) => String(n).repeat(40);

function commit(n: number, parents: number[], subject = `Commit ${String(n)}`): CommitSummary {
  return {
    id: id(n),
    parents: parents.map(id),
    authorName: n % 2 === 0 ? 'Alice Example' : 'Bob Example',
    authorEmail: n % 2 === 0 ? 'alice@example.com' : 'bob@example.com',
    authorDate: '2026-01-05T09:00:00Z',
    subject,
  };
}

const merge = commit(3, [2, 1], "Merge branch 'topic'");
const commits = [merge, commit(2, [0]), commit(1, [0]), commit(0, [])];
const firstPage: LogPage = {
  commits,
  hasMore: false,
  suggestCommitGraph: false,
  graph: [
    {
      lane: 0,
      lines: [
        { kind: 'FromCommit', from: 0, to: 0 },
        { kind: 'FromCommit', from: 0, to: 1 },
      ],
    },
    {
      lane: 0,
      lines: [
        { kind: 'IntoCommit', from: 0, to: 0 },
        { kind: 'Through', from: 1, to: 1 },
        { kind: 'FromCommit', from: 0, to: 0 },
      ],
    },
    {
      lane: 1,
      lines: [
        { kind: 'Through', from: 0, to: 0 },
        { kind: 'IntoCommit', from: 1, to: 1 },
        { kind: 'FromCommit', from: 1, to: 0 },
      ],
    },
    { lane: 0, lines: [{ kind: 'IntoCommit', from: 0, to: 0 }] },
  ],
};

const refs: GitRef[] = [
  { kind: 'Branch', name: 'main', fullName: 'refs/heads/main', commit: merge.id, isHead: true },
  { kind: 'Tag', name: 'v1.0', fullName: 'refs/tags/v1.0', commit: id(0), isHead: false },
];

function detail(n: number): CommitDetail {
  const summary = commits.find((c) => c.id === id(n)) ?? commit(n, []);
  const person = { name: summary.authorName, email: summary.authorEmail, date: summary.authorDate };
  return {
    id: summary.id,
    parents: summary.parents,
    author: person,
    committer: person,
    message: `${summary.subject}\n\nThe body of commit ${String(n)}.\n`,
    signature: { status: 'None', signer: null },
    files: [
      {
        type: 'Modified',
        path: 'src/app.ts',
        originalPath: null,
        similarity: null,
        additions: 3,
        deletions: 2,
      },
    ],
  };
}

function handlers(overrides: Record<string, Handler> = {}): Record<string, Handler> {
  return {
    'GET /api/settings': () =>
      json({ preferences: { theme: 'System', changeListLayout: 'Flat' }, recentRepositories: [] }),
    [`GET /api/repos/${repoId}/refs`]: () => json(refs),
    [`GET /api/repos/${repoId}/summary`]: () =>
      json({
        branch: { commit: merge.id, head: 'main', upstream: null, ahead: null, behind: null },
        operation: null,
        changes: { staged: 0, unstaged: 0, untracked: 0, conflicts: 0 },
      }),
    [`GET /api/repos/${repoId}/log`]: () => json(firstPage),
    [`GET /api/repos/${repoId}/commit/${id(3)}`]: () => json(detail(3)),
    [`GET /api/repos/${repoId}/commit/${id(2)}`]: () => json(detail(2)),
    [`GET /api/repos/${repoId}/commit/${id(1)}`]: () => json(detail(1)),
    ...overrides,
  };
}

function LocationProbe() {
  const current = useLocation();
  return <span data-testid="location">{`${current.pathname}${current.search}`}</span>;
}

function location(): string {
  return screen.getByTestId('location').textContent;
}

function renderHistory(search = '') {
  const router = createMemoryRouter(
    [
      {
        path: '/repo/:repoId/history',
        element: (
          <>
            <HistoryView />
            <LocationProbe />
          </>
        ),
      },
    ],
    { initialEntries: [`/repo/${repoId}/history${search}`] },
  );
  return render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <RouterProvider router={router} />
    </QueryClientProvider>,
  );
}

describe('HistoryView', () => {
  afterEach(() => {
    cleanup();
    vi.unstubAllGlobals();
  });

  it('lists all refs with the graph and ref labels', async () => {
    const calls = mockApi(handlers());
    renderHistory();

    const list = await screen.findByRole('listbox', { name: 'Commits' });
    const rows = within(list).getAllByRole('option');
    expect(rows.map((row) => row.textContent)).toEqual([
      expect.stringContaining("Merge branch 'topic'"),
      expect.stringContaining('Commit 2'),
      expect.stringContaining('Commit 1'),
      expect.stringContaining('Commit 0'),
    ]);
    expect(within(rows[0] as HTMLElement).getByText('main')).toBeDefined();
    expect(within(rows[3] as HTMLElement).getByText('v1.0')).toBeDefined();
    expect(rows.map((row) => row.querySelector('svg')?.getAttribute('data-lane'))).toEqual([
      '0',
      '0',
      '1',
      '0',
    ]);
    expect(calls).toContain(`GET /api/repos/${repoId}/log?all=true&skip=0`);
  });

  it('shows the selected commit with its parents and children, and follows them', async () => {
    mockApi(handlers());
    renderHistory();

    fireEvent.click(await screen.findByRole('option', { name: /Commit 2/ }));

    const detailPane = await screen.findByRole('region', { name: 'Commit detail' });
    await within(detailPane).findByText('The body of commit 2.');
    expect(within(detailPane).getByRole('heading').textContent).toBe('Commit 2');
    expect(within(detailPane).getByText('+3')).toBeDefined();
    expect(location()).toContain(`commit=${id(2)}`);

    fireEvent.click(within(detailPane).getByRole('button', { name: id(3).slice(0, 7) }));

    await waitFor(() => {
      expect(location()).toContain(`commit=${id(3)}`);
    });
    expect(await screen.findByRole('heading', { name: "Merge branch 'topic'" })).toBeDefined();
    expect(screen.getByRole('option', { selected: true }).textContent).toContain("Merge branch 'topic'");
  });

  it('moves the selection with the keyboard', async () => {
    mockApi(handlers());
    renderHistory(`?commit=${id(3)}`);
    const list = await screen.findByRole('listbox', { name: 'Commits' });

    fireEvent.keyDown(list, { key: 'ArrowDown' });
    fireEvent.keyDown(list, { key: 'j' });

    await waitFor(() => {
      expect(location()).toContain(`commit=${id(1)}`);
    });
    fireEvent.keyDown(list, { key: 'Home' });
    await waitFor(() => {
      expect(location()).toContain(`commit=${id(3)}`);
    });
  });

  it('loads the next page and continues the list', async () => {
    const calls = mockApi(
      handlers({
        [`GET /api/repos/${repoId}/log`]: (_request, url) =>
          url.searchParams.get('skip') === '0'
            ? json({
                ...firstPage,
                commits: commits.slice(0, 2),
                graph: firstPage.graph?.slice(0, 2),
                hasMore: true,
              })
            : json({ ...firstPage, commits: commits.slice(2), graph: firstPage.graph?.slice(2) }),
      }),
    );
    renderHistory();

    await screen.findByRole('option', { name: /Commit 0/ });
    expect(calls).toContain(`GET /api/repos/${repoId}/log?all=true&skip=2`);
    expect(screen.getAllByRole('option')).toHaveLength(4);
  });

  it('passes the filters of the URL and lists without a graph when git cannot draw one', async () => {
    const calls = mockApi(
      handlers({
        [`GET /api/repos/${repoId}/log`]: () => json({ ...firstPage, graph: null }),
      }),
    );
    renderHistory('?ref=main&author=alice%40example.com&text=fix');

    const list = await screen.findByRole('listbox', { name: 'Commits' });
    expect(list.querySelector('svg')).toBeNull();
    expect(calls).toContain(
      `GET /api/repos/${repoId}/log?ref=main&author=alice%40example.com&text=fix&regex=false&matchCase=false&skip=0`,
    );
  });

  it('suggests a commit-graph file when the history was slow', async () => {
    mockApi(
      handlers({ [`GET /api/repos/${repoId}/log`]: () => json({ ...firstPage, suggestCommitGraph: true }) }),
    );
    renderHistory();

    const notice = await screen.findByRole('status');
    expect(notice.textContent).toContain('git commit-graph write --reachable --changed-paths');
    fireEvent.click(within(notice).getByRole('button', { name: 'Dismiss' }));
    expect(screen.queryByRole('status')).toBeNull();
  });
});
