import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { removeClipboard, stubClipboard } from '../test/clipboard';
import type { CommitSummary } from '../api/history';
import { CommitList } from './CommitList';

const commits: CommitSummary[] = [1, 2, 3].map((n) => ({
  id: String(n).repeat(40),
  parents: [],
  authorName: 'Alice Example',
  authorEmail: 'alice@example.com',
  authorDate: '2026-01-05T09:00:00Z',
  subject: `Commit ${String(n)}`,
}));

function renderList(selectedId: string | null, onSelect = vi.fn()) {
  render(
    <QueryClientProvider client={new QueryClient()}>
      <div style={{ height: 400 }}>
        <CommitList
          commits={commits}
          graph={null}
          lanes={0}
          labels={new Map()}
          selectedId={selectedId}
          more="none"
          onLoadMore={vi.fn()}
          onSelect={onSelect}
          now={new Date('2026-01-06T09:00:00Z')}
        />
      </div>
    </QueryClientProvider>,
  );
  return { list: screen.getByRole('listbox', { name: 'Commits' }), onSelect };
}

describe('CommitList', () => {
  afterEach(() => {
    cleanup();
    vi.unstubAllGlobals();
    removeClipboard();
  });

  it('moves the selection with J and K', async () => {
    const { list, onSelect } = renderList(commits[1]?.id ?? null);

    fireEvent.keyDown(list, { key: 'j' });
    fireEvent.keyDown(list, { key: 'k' });

    await waitFor(() => {
      expect(onSelect.mock.calls.map(([commit]) => (commit as CommitSummary).subject)).toEqual([
        'Commit 3',
        'Commit 1',
      ]);
    });
  });

  it('copies the selected commit id with Ctrl+C and the subject from the context menu', async () => {
    const { writeText } = stubClipboard();
    const { list } = renderList(commits[0]?.id ?? null);

    fireEvent.keyDown(list, { key: 'c', code: 'KeyC', ctrlKey: true });
    await waitFor(() => {
      expect(writeText).toHaveBeenCalledWith('1'.repeat(40));
    });

    fireEvent.keyDown(list, { key: 'F10', shiftKey: true });
    const menu = screen.getByRole('menu', { name: 'Commit 1111111' });
    fireEvent.click(within(menu).getByRole('menuitem', { name: 'Copy subject' }));

    await waitFor(() => {
      expect(writeText).toHaveBeenLastCalledWith('Commit 1');
    });
    expect(screen.queryByRole('menu')).toBeNull();
  });

  it('shows why copying failed until it is dismissed', async () => {
    stubClipboard(() => Promise.reject(new Error('The clipboard is not available.')));
    const { list } = renderList(commits[0]?.id ?? null);

    fireEvent.keyDown(list, { key: 'c', code: 'KeyC', ctrlKey: true });

    expect(await screen.findByText('The clipboard is not available.')).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: 'Dismiss' }));
    await waitFor(() => {
      expect(screen.queryByRole('alert')).toBeNull();
    });
  });
});
