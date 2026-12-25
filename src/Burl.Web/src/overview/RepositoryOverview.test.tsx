import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, render, screen, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { CommitSummary } from '../api/history';
import { json, mockApi, problem } from '../test/mockApi';
import { testTip } from '../test/refs';
import { RepositoryOverview } from './RepositoryOverview';

const repoId = '00000000000000aa';
const path = `/api/repos/${repoId}`;
const id = 'a'.repeat(40);

const commit: CommitSummary = {
  id,
  parents: [],
  authorName: 'Alice Example',
  authorEmail: 'alice@example.com',
  authorDate: '2026-01-05T09:00:00Z',
  subject: 'Add retry queue',
};

function api(commitId: string | null) {
  return {
    [`GET ${path}/status`]: () =>
      json({
        branch: { commit: commitId, head: 'main', upstream: 'origin/main', ahead: 2, behind: 0 },
        operation: null,
        changes: { staged: 1, unstaged: 2, untracked: 0, conflicted: 0 },
        entries: [],
      }),
    [`GET ${path}/log`]: () =>
      json({ commits: [commit], hasMore: true, suggestCommitGraph: false, graph: null }),
    [`GET ${path}/refs`]: () =>
      json({
        unreadable: [],
        refs: [
          {
            kind: 'Branch',
            name: 'main',
            fullName: 'refs/heads/main',
            commit: id,
            isHead: true,
            upstream: 'origin/main',
            tip: testTip,
          },
        ],
      }),
    [`POST ${path}/refs/tracking`]: () =>
      json([{ branch: 'refs/heads/main', upstream: 'origin/main', gone: false, ahead: 2, behind: 0 }]),
    [`GET ${path}/stashes`]: () =>
      json([{ name: 'stash@{0}', message: 'On main: try a cache', commit, untrackedCommit: null }]),
  };
}

function renderOverview(props: { showChanges?: boolean; showCommits?: boolean }) {
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <MemoryRouter>
        <RepositoryOverview repoId={repoId} hint="Select a file." {...props} />
      </MemoryRouter>
    </QueryClientProvider>,
  );
}

describe('RepositoryOverview', () => {
  afterEach(() => {
    cleanup();
    vi.unstubAllGlobals();
  });

  it('links the last commits, branches and stashes to their views', async () => {
    const calls = mockApi(api(id));
    renderOverview({ showCommits: true });

    const commits = await screen.findByRole('region', { name: 'Last commits' });
    expect(
      within(commits)
        .getByRole('link', { name: /Add retry queue/ })
        .getAttribute('href'),
    ).toBe(`/repo/${repoId}/history?commit=${id}`);
    const branches = screen.getByRole('region', { name: 'Recent branches' });
    expect(await within(branches).findByTitle('2 ahead, 0 behind origin/main')).toBeDefined();
    expect(within(branches).getByRole('link', { name: /^main/ }).getAttribute('href')).toBe(
      `/repo/${repoId}/history?ref=refs%2Fheads%2Fmain`,
    );
    const stashes = screen.getByRole('region', { name: 'Stashes' });
    expect(
      within(stashes)
        .getByRole('link', { name: /try a cache/ })
        .getAttribute('href'),
    ).toBe(`/repo/${repoId}/stashes?stash=${id}`);
    expect(screen.getByText('2 commits to push (origin/main).')).toBeDefined();
    expect(screen.queryByRole('region', { name: 'Working tree' })).toBeNull();
    expect(calls).toContain(`GET ${path}/log?ref=HEAD&take=5`);
  });

  it('shows the changes of the working tree where the view lists the commits itself', async () => {
    const calls = mockApi(api(id));
    renderOverview({ showChanges: true });

    const link = await screen.findByRole('link', { name: '1 staged, 2 unstaged' });
    expect(link.getAttribute('href')).toBe(`/repo/${repoId}/changes`);
    expect(calls.some((call) => call.includes('/log'))).toBe(false);
  });

  it('reads no history before the first commit', async () => {
    const calls = mockApi(api(null));
    renderOverview({ showCommits: true });

    await screen.findByRole('region', { name: 'Stashes' });
    expect(calls.some((call) => call.includes('/log'))).toBe(false);
  });

  it('says why something is missing', async () => {
    mockApi({ ...api(id), [`GET ${path}/refs`]: () => problem(500, 'git-failed', 'git ended with 128.') });
    renderOverview({ showCommits: true });

    expect(await screen.findByText(/git ended with 128/)).toBeDefined();
    expect(await screen.findByRole('region', { name: 'Last commits' })).toBeDefined();
  });
});
