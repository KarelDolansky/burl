import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { UndoableDiscard } from '../api/changes';
import { json, mockApi } from '../test/mockApi';
import { DiscardedChangesDialog } from './DiscardedChangesDialog';

const repoId = '00000000000000aa';

function renderDialog(discards: UndoableDiscard[], failure: Error | null = null) {
  mockApi({ [`GET /api/repos/${repoId}/discard`]: () => json(discards) });
  const onRestore = vi.fn();
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <DiscardedChangesDialog
        repoId={repoId}
        pending={false}
        failure={failure}
        onDismissFailure={vi.fn()}
        onRestore={onRestore}
        onClose={vi.fn()}
      />
    </QueryClientProvider>,
  );
  return { onRestore };
}

describe('DiscardedChangesDialog', () => {
  afterEach(() => {
    cleanup();
    vi.unstubAllGlobals();
  });

  it('names the files of each discard and restores one', async () => {
    const { onRestore } = renderDialog([
      {
        backupId: 'second',
        created: '2026-01-03T10:00:00+00:00',
        paths: ['a.txt', 'b.txt', 'c.txt'],
        cause: 'Abort',
        interrupted: 'Discard',
      },
      {
        backupId: 'first',
        created: '2026-01-02T10:00:00+00:00',
        paths: ['notes.md'],
        cause: 'Discard',
        interrupted: null,
      },
    ]);

    const row = await screen.findByRole('listitem', { name: 'a.txt' });
    expect(row.textContent).toContain('and 2 other files');
    expect(row.textContent).toContain('replaced when an operation was aborted (interrupted)');
    const other = screen.getByRole('listitem', { name: 'notes.md' }).textContent;
    expect(other).not.toContain('other');
    expect(other).not.toContain('interrupted');

    fireEvent.click(within(row).getByRole('button', { name: 'Restore' }));
    expect(onRestore).toHaveBeenCalledWith('second');
  });

  it('says why a discard was not restored', async () => {
    renderDialog([], new Error('a.txt changed after the discard.'));

    expect(await screen.findByText('a.txt changed after the discard.')).toBeDefined();
    expect(await screen.findByText('There are no discarded changes to restore.')).toBeDefined();
  });
});
