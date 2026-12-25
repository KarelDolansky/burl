import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { UndoableDiscard } from '../api/changes';
import { json, mockApi } from '../test/mockApi';
import { RepositoryStatesProvider } from '../app/RepositoryStatesProvider';
import { InterruptedDiscardNotice } from './InterruptedDiscardNotice';

const repoId = '00000000000000aa';

const discard: UndoableDiscard = {
  backupId: 'first',
  created: '2026-01-02T10:00:00+00:00',
  paths: ['a.txt', 'b.txt'],
  cause: 'Abort',
  interrupted: 'Discard',
};

function renderNotice(discards: UndoableDiscard[]) {
  const answered = vi.fn(() => json(discards));
  mockApi({ [`GET /api/repos/${repoId}/discard`]: answered });
  const onShow = vi.fn();
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <RepositoryStatesProvider>
        <InterruptedDiscardNotice repoId={repoId} onShow={onShow} />
      </RepositoryStatesProvider>
    </QueryClientProvider>,
  );
  return { answered, onShow };
}

describe('InterruptedDiscardNotice', () => {
  afterEach(() => {
    cleanup();
    vi.unstubAllGlobals();
  });

  it('leads to the copies of an interrupted abort until it is dismissed', async () => {
    const { onShow } = renderNotice([{ ...discard, backupId: 'newer', interrupted: null }, discard]);

    const notice = await screen.findByRole('region', { name: 'Interrupted discard' });
    expect(notice.textContent).toContain('stopped while an operation was being aborted');
    expect(notice.textContent).toContain('2 files are not as before');

    fireEvent.click(screen.getByRole('button', { name: 'Restore…' }));
    expect(onShow).toHaveBeenCalledOnce();

    fireEvent.click(screen.getByRole('button', { name: 'Dismiss' }));
    expect(screen.queryByRole('region')).toBeNull();
  });

  it('names an interrupted undo', async () => {
    renderNotice([{ ...discard, paths: ['a.txt'], interrupted: 'Undo' }]);

    const notice = await screen.findByRole('region', { name: 'Interrupted discard' });
    expect(notice.textContent).toContain(
      'stopped while files were being restored. One file is not as before',
    );
  });

  it('says nothing about discards that ran to their end', async () => {
    const { answered } = renderNotice([{ ...discard, interrupted: null }]);

    await waitFor(() => {
      expect(answered).toHaveBeenCalled();
    });
    expect(screen.queryByRole('region')).toBeNull();
  });
});
