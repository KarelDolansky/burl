import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { CommitSummary } from '../api/history';
import { commands } from '../keyboard/commands';
import { KeyboardContext, type KeyboardContextValue } from '../keyboard/keyboardContext';
import { Keymap, noOverrides } from '../keyboard/keymap';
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

function renderOverview(
  props: { showChanges?: boolean; showCommits?: boolean },
  run: KeyboardContextValue['run'] = () => false,
) {
  const keyboard: KeyboardContextValue = {
    keymap: new Keymap(commands, noOverrides),
    register: () => () => undefined,
    isAvailable: () => true,
    run,
    enterModal: () => () => undefined,
  };
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <KeyboardContext value={keyboard}>
        <MemoryRouter>
          <RepositoryOverview repoId={repoId} hint="Select a file." {...props} />
        </MemoryRouter>
      </KeyboardContext>
    </QueryClientProvider>,
  );
}

const unreadable = {
  ...api(id),
  [`GET ${path}/status`]: () =>
    problem(409, 'head-unreadable', 'git cannot read the last commit.', { branch: 'main' }),
};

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
    expect(screen.queryByRole('button')).toBeNull();
  });

  it('leads to earlier commits when git cannot read the last one', async () => {
    const run = vi.fn(() => true);
    mockApi(unreadable);
    renderOverview({ showChanges: true }, run);

    fireEvent.click(await screen.findByRole('button', { name: 'Lost commits…' }));
    fireEvent.click(screen.getByRole('button', { name: 'History' }));

    expect(screen.getByRole('alert').textContent).toContain('git cannot read the last commit.');
    expect(run.mock.calls).toEqual([['branch.recover'], ['view.history']]);
  });

  it('leads to the branches when git has the current one under another name', async () => {
    const run = vi.fn<KeyboardContextValue['run']>(() => true);
    mockApi({
      ...unreadable,
      [`GET ${path}/status`]: () =>
        problem(409, 'head-unreadable', 'Switch to it.', { branch: 'fix/two', stored: 'Fix/two' }),
    });
    renderOverview({ showChanges: true }, run);

    fireEvent.click(await screen.findByRole('button', { name: 'Switch to a branch…' }));

    expect(run.mock.calls).toEqual([['branch.switch']]);
    expect(screen.queryByRole('button', { name: 'Lost commits…' })).toBeNull();
  });

  it('leaves the failed status to the view with the changes', async () => {
    mockApi(unreadable);
    renderOverview({ showCommits: true });

    expect(await screen.findByRole('region', { name: 'Stashes' })).toBeDefined();
    expect(screen.queryByRole('alert')).toBeNull();
  });
});
