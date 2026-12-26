import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { LostCommit } from '../api/branches';
import { json, mockApi } from '../test/mockApi';
import { LostCommitsDialog } from './LostCommitsDialog';

const repoId = '00000000000000aa';

function lost(id: string, subject: string, commits: number, lostBy: string | null): LostCommit {
  return {
    commit: {
      id,
      parents: [],
      authorName: 'Alice Example',
      authorEmail: 'alice@example.com',
      authorDate: '2026-01-02T10:00:00+01:00',
      subject,
    },
    commits,
    lostBy,
    lostAt: lostBy === null ? null : '2026-01-03T10:00:00+01:00',
  };
}

function renderDialog(
  entries: LostCommit[],
  onCreateBranch?: (commit: LostCommit['commit']) => void,
  keepsReflog = true,
) {
  mockApi({
    'GET /api/repos': () => json([{ id: repoId, keepsReflog }]),
    [`GET /api/repos/${repoId}/lost-commits`]: () => json(entries),
  });
  const onShowHistory = vi.fn();
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <LostCommitsDialog
        repoId={repoId}
        onCreateBranch={onCreateBranch}
        onShowHistory={onShowHistory}
        onClose={vi.fn()}
      />
    </QueryClientProvider>,
  );
  return { onShowHistory };
}

describe('LostCommitsDialog', () => {
  afterEach(() => {
    cleanup();
    vi.unstubAllGlobals();
  });

  it('says how each commit was lost and how many a branch brings back', async () => {
    const first = lost('a'.repeat(40), 'Add retries', 3, 'reset: moving to HEAD~3');
    const second = lost('b'.repeat(40), 'Tpyo', 1, null);
    const onCreateBranch = vi.fn();
    const { onShowHistory } = renderDialog([first, second], onCreateBranch);

    const row = await screen.findByRole('listitem', { name: 'Add retries' });
    expect(row.textContent).toContain('and 2 commits before it');
    expect(row.textContent).toContain('reset: moving to HEAD~3');
    expect(screen.getByRole('listitem', { name: 'Tpyo' }).textContent).not.toContain('before it');

    fireEvent.click(within(row).getByRole('button', { name: 'New branch…' }));
    expect(onCreateBranch).toHaveBeenCalledWith(first.commit);
    fireEvent.click(within(row).getByRole('button', { name: 'Show' }));
    expect(onShowHistory).toHaveBeenCalledWith(first.commit);
  });

  it('offers no branch in a repository Burl only reads', async () => {
    renderDialog([lost('a'.repeat(40), 'Add retries', 1, null)]);

    await screen.findByRole('listitem', { name: 'Add retries' });
    expect(screen.queryByRole('button', { name: 'New branch…' })).toBeNull();
  });

  it('says when nothing is lost', async () => {
    renderDialog([]);

    expect(await screen.findByText('There are no lost commits.')).toBeDefined();
  });

  it('does not say so when git keeps no reflog', async () => {
    renderDialog([], undefined, false);

    expect(await screen.findByText(/keeps no reflog/)).toBeDefined();
    expect(screen.queryByText('There are no lost commits.')).toBeNull();
  });
});
