import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { createMemoryRouter, RouterProvider, useLocation } from 'react-router';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { CommitDetail, CommitSummary, GitRef, LogPage } from '../api/history';
import { json, mockApi, problem, type Handler } from '../test/mockApi';
import { defaultPreferences } from '../test/preferences';
import { RepositoryStatesProvider } from '../app/RepositoryStatesProvider';
import { EditBuffersProvider } from '../edit/EditBuffersProvider';
import { HistoryView } from './HistoryView';
import { testTip } from '../test/refs';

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
  {
    kind: 'Branch',
    name: 'main',
    fullName: 'refs/heads/main',
    commit: merge.id,
    isHead: true,
    tip: testTip,
    upstream: null,
  },
  {
    kind: 'Branch',
    name: 'topic',
    fullName: 'refs/heads/topic',
    commit: id(1),
    isHead: false,
    tip: testTip,
    upstream: 'refs/remotes/origin/topic',
  },
  {
    kind: 'RemoteBranch',
    name: 'origin/topic',
    fullName: 'refs/remotes/origin/topic',
    commit: id(0),
    isHead: false,
    tip: testTip,
  },
  { kind: 'Tag', name: 'v1.0', fullName: 'refs/tags/v1.0', commit: id(0), isHead: false, tip: testTip },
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
    'GET /api/settings': () => json({ preferences: defaultPreferences, recentRepositories: [] }),
    [`GET /api/repos/${repoId}/refs`]: () => json({ refs, unreadable: [] }),
    [`GET /api/repos/${repoId}/status`]: () =>
      json({
        branch: { commit: merge.id, head: 'main', upstream: null, ahead: null, behind: null },
        operation: null,
        changes: { staged: 0, unstaged: 0, untracked: 0, conflicted: 0 },
        entries: [],
      }),
    [`GET /api/repos/${repoId}/log`]: () => json(firstPage),
    [`GET /api/repos/${repoId}/authors`]: () =>
      json({
        me: 'alice@example.com',
        all: [
          { id: 'alice@example.com', name: 'Alice Example', email: 'alice@example.com', commits: 2 },
          { id: 'bob@example.com', name: 'Bob Example', email: 'bob@example.com', commits: 2 },
          { id: 'fred <>', name: 'fred', email: '', commits: 1 },
          { id: 'joe <>', name: 'joe', email: '', commits: 1 },
        ],
      }),
    [`GET /api/repos/${repoId}/favourites`]: () => json([]),
    [`POST /api/repos/${repoId}/refs/tracking`]: () =>
      json([
        {
          branch: 'refs/heads/topic',
          upstream: 'refs/remotes/origin/topic',
          gone: false,
          ahead: 2,
          behind: 1,
        },
      ]),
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
      <RepositoryStatesProvider>
        <EditBuffersProvider>
          <RouterProvider router={router} />
        </EditBuffersProvider>
      </RepositoryStatesProvider>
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
    expect(calls).toContain(`GET /api/repos/${repoId}/log?all=true&lanes=24&skip=0`);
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
    expect(
      within(screen.getByRole('listbox', { name: 'Commits' })).getByRole('option', { selected: true })
        .textContent,
    ).toContain("Merge branch 'topic'");
  });

  it('opens the commit and its issue references on GitHub', async () => {
    const opened: string[] = [];
    mockApi(
      handlers({
        [`GET /api/repos/${repoId}/github`]: () =>
          json({
            repository: {
              remote: 'origin',
              owner: 'example-org',
              name: 'app',
              url: 'https://github.com/example-org/app',
            },
          }),
        [`GET /api/repos/${repoId}/commit/${id(2)}`]: () =>
          json({ ...detail(2), message: 'Commit 2\n\nFixes #42.\n' }),
        'POST /api/app/open-web-page': async (request) => {
          opened.push(((await request.json()) as { url: string }).url);
          return new Response(null, { status: 204 });
        },
      }),
    );
    renderHistory();

    fireEvent.click(await screen.findByRole('option', { name: /Commit 2/ }));
    const detailPane = await screen.findByRole('region', { name: 'Commit detail' });
    fireEvent.click(await within(detailPane).findByRole('button', { name: 'Open on GitHub' }));
    fireEvent.click(within(detailPane).getByRole('button', { name: '#42' }));

    await waitFor(() => {
      expect(opened).toEqual([
        `https://github.com/example-org/app/commit/${id(2)}`,
        'https://github.com/example-org/app/issues/42',
      ]);
    });
  });

  it('shows the checks of commits on GitHub and the title of a referenced issue', async () => {
    const opened: string[] = [];
    const asked: string[][] = [];
    mockApi(
      handlers({
        [`GET /api/repos/${repoId}/github`]: () =>
          json({
            repository: {
              remote: 'origin',
              owner: 'example-org',
              name: 'app',
              url: 'https://github.com/example-org/app',
            },
          }),
        [`POST /api/repos/${repoId}/github/checks`]: async (request) => {
          asked.push(((await request.json()) as { commits: string[] }).commits);
          return json({
            commits: [
              {
                commit: id(2),
                state: 'Failure',
                passed: 2,
                failed: 1,
                pending: 0,
                url: 'https://github.com/example-org/app/actions/runs/20',
              },
            ],
          });
        },
        [`GET /api/repos/${repoId}/github/issues/42`]: () =>
          json({
            number: 42,
            title: 'Crash on start',
            state: 'Closed',
            isPullRequest: false,
            isDraft: false,
            url: 'https://github.com/example-org/app/issues/42',
          }),
        [`GET /api/repos/${repoId}/commit/${id(2)}`]: () =>
          json({ ...detail(2), message: 'Commit 2\n\nFixes #42.\n' }),
        'POST /api/app/open-web-page': async (request) => {
          opened.push(((await request.json()) as { url: string }).url);
          return new Response(null, { status: 204 });
        },
      }),
    );
    renderHistory();

    const failed = await screen.findByRole('button', { name: 'Checks failed: 2 passed, 1 failed' });
    expect(asked).toEqual([commits.map((commit) => commit.id)]);
    fireEvent.click(failed);
    await waitFor(() => {
      expect(opened).toEqual(['https://github.com/example-org/app/actions/runs/20']);
    });
    expect(location()).not.toContain(`commit=${id(2)}`);

    fireEvent.click(screen.getByRole('option', { name: /Commit 2/ }));
    const detailPane = await screen.findByRole('region', { name: 'Commit detail' });
    const reference = await within(detailPane).findByRole('button', { name: '#42' });
    fireEvent.mouseEnter(reference);
    await waitFor(() => {
      expect(reference.title).toBe('#42 Crash on start (closed issue)');
    });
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
    expect(calls).toContain(`GET /api/repos/${repoId}/log?all=true&lanes=24&skip=2`);
    expect(within(screen.getByRole('listbox', { name: 'Commits' })).getAllByRole('option')).toHaveLength(4);
  });

  it('loads a page that failed again only when the user asks for it', async () => {
    let available = false;
    const calls = mockApi(
      handlers({
        [`GET /api/repos/${repoId}/log`]: (_request, url) => {
          if (url.searchParams.get('skip') === '0') {
            return json({ ...firstPage, commits: commits.slice(0, 2), graph: null, hasMore: true });
          }
          return available
            ? json({ ...firstPage, commits: commits.slice(2), graph: null })
            : problem(500, 'git-command-failed', 'The connection was closed.');
        },
      }),
    );
    const nextPages = () => calls.filter((call) => call.endsWith('skip=2')).length;
    renderHistory();

    const retry = await screen.findByRole('button', { name: 'Retry' });
    expect(screen.getByText('The connection was closed.')).toBeTruthy();
    const list = within(screen.getByRole('listbox', { name: 'Commits' }));
    expect(list.getAllByRole('option')).toHaveLength(2);
    expect(nextPages()).toBe(1);

    available = true;
    fireEvent.click(retry);
    await list.findByRole('option', { name: /Commit 0/ });
    expect(nextPages()).toBe(2);
    expect(screen.queryByText('The connection was closed.')).toBeNull();
    expect(screen.queryByRole('button', { name: 'Retry' })).toBeNull();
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
      `GET /api/repos/${repoId}/log?ref=main&author=alice%40example.com&text=fix&regex=false&matchCase=false&lanes=24&skip=0`,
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

  it('limits the history to the branches chosen in the tree', async () => {
    const calls = mockApi(handlers());
    renderHistory();
    const tree = await screen.findByRole('listbox', { name: 'Branches and tags' });

    fireEvent.click(await within(tree).findByRole('option', { name: 'topic' }));
    await waitFor(() => {
      expect(location()).toContain('ref=refs%2Fheads%2Ftopic');
    });
    fireEvent.click(within(tree).getByRole('option', { name: 'main' }), { ctrlKey: true });

    await waitFor(() => {
      expect(calls).toContain(
        `GET /api/repos/${repoId}/log?ref=refs%2Fheads%2Ftopic&ref=refs%2Fheads%2Fmain&lanes=24&skip=0`,
      );
    });
    const chips = screen.getByRole('list', { name: 'Active filters' });
    expect(within(chips).getByText('Branch: topic')).toBeDefined();
    expect(within(chips).getByText('Branch: main')).toBeDefined();
    expect(within(tree).getAllByRole('option', { selected: true })).toHaveLength(2);

    fireEvent.click(screen.getByRole('button', { name: 'All branches and tags' }));
    await waitFor(() => {
      expect(location()).not.toContain('ref=');
    });
    expect(screen.queryByRole('list', { name: 'Active filters' })).toBeNull();
  });

  it('marks favourites and shows ahead and behind of the branches on screen', async () => {
    let saved: string[] = [];
    const calls = mockApi(
      handlers({
        [`GET /api/repos/${repoId}/favourites`]: () => json(saved),
        [`PUT /api/repos/${repoId}/favourites`]: async (request) => {
          saved = ((await request.json()) as { refs: string[] }).refs;
          return json(saved);
        },
      }),
    );
    renderHistory();
    const tree = await screen.findByRole('listbox', { name: 'Branches and tags' });

    expect(await within(tree).findByText('↑2 ↓1')).toBeDefined();
    expect(calls).toContain(`POST /api/repos/${repoId}/refs/tracking`);

    fireEvent.click(within(tree).getByRole('button', { name: 'Add topic to favourites' }));

    expect(await within(tree).findByRole('button', { name: /^Favourites/ })).toBeDefined();
    await waitFor(() => {
      expect(saved).toEqual(['refs/heads/topic']);
    });
    expect(within(tree).getAllByRole('button', { name: 'Remove topic from favourites' })).toHaveLength(2);
  });

  it('filters by user, date and text and removes the filters by their chips', async () => {
    const calls = mockApi(handlers());
    renderHistory();
    await screen.findByRole('listbox', { name: 'Commits' });
    const toolbar = screen.getByRole('toolbar', { name: 'Filters' });

    fireEvent.click(within(toolbar).getByRole('button', { name: /User/ }));
    fireEvent.click(await screen.findByRole('checkbox', { name: 'Me (alice@example.com)' }));
    await waitFor(() => {
      expect(location()).toContain('author=alice%40example.com');
    });

    fireEvent.click(within(toolbar).getByRole('button', { name: /Date/ }));
    fireEvent.click(await screen.findByRole('button', { name: 'Last 7 days' }));
    await waitFor(() => {
      expect(location()).toMatch(/since=\d{4}-\d{2}-\d{2}/);
    });
    expect(screen.queryByRole('dialog', { name: 'Date' })).toBeNull();

    fireEvent.change(within(toolbar).getByRole('searchbox', { name: 'Search messages, ids and authors' }), {
      target: { value: 'fix' },
    });
    await waitFor(() => {
      expect(location()).toContain('text=fix');
    });
    await waitFor(() => {
      expect(
        calls.some((call) => call.includes('author=alice%40example.com') && call.includes('text=fix')),
      ).toBe(true);
    });

    fireEvent.click(screen.getByRole('button', { name: 'Remove Text: fix' }));
    await waitFor(() => {
      expect(location()).not.toContain('text=');
    });
    expect(
      within(toolbar).getByRole<HTMLInputElement>('searchbox', { name: 'Search messages, ids and authors' })
        .value,
    ).toBe('');

    fireEvent.click(screen.getByRole('button', { name: 'Clear all' }));
    await waitFor(() => {
      expect(location()).toBe(`/repo/${repoId}/history`);
    });
  });

  it('reads the authors only for the user filter', async () => {
    const calls = mockApi(handlers());
    renderHistory();
    await screen.findByRole('listbox', { name: 'Commits' });
    const authors = `GET /api/repos/${repoId}/authors`;
    expect(calls).not.toContain(authors);

    fireEvent.click(screen.getByRole('button', { name: /User/ }));
    expect(screen.getByText('Loading…')).toBeDefined();
    fireEvent.click(await screen.findByRole('checkbox', { name: 'Me (alice@example.com)' }));
    await waitFor(() => {
      expect(location()).toContain('author=alice%40example.com');
    });
    expect(await screen.findByText('User: me (alice@example.com)')).toBeDefined();
    expect(calls.filter((call) => call === authors)).toHaveLength(1);
  });

  it('tells authors without an e-mail apart', async () => {
    mockApi(handlers());
    renderHistory();
    await screen.findByRole('listbox', { name: 'Commits' });

    fireEvent.click(screen.getByRole('button', { name: /User/ }));
    fireEvent.click(await screen.findByRole('checkbox', { name: /^joe <>/ }));

    expect(await screen.findByText('User: joe <>')).toBeDefined();
    expect(screen.getByRole<HTMLInputElement>('checkbox', { name: /^joe <>/ }).checked).toBe(true);
    expect(screen.getByRole<HTMLInputElement>('checkbox', { name: /^fred <>/ }).checked).toBe(false);
  });
});
