import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { RestoredTabs, SkippedTab } from '../api/appState';
import { json, mockApi, type Handler } from '../test/mockApi';
import { RestoreNotice } from './RestoreNotice';
import { TabSession } from './tabSession';
import { TabSessionProvider } from './TabSessionProvider';

const gone: SkippedTab = { path: '/work/gone', reason: 'The folder no longer exists.', canRetry: false };
const unreachable: SkippedTab = {
  path: 'ssh://server.test/work/app',
  reason: 'Cannot connect to server.test.',
  canRetry: true,
};

describe('RestoreNotice', () => {
  afterEach(() => {
    cleanup();
    vi.unstubAllGlobals();
  });

  function show(skipped: SkippedTab[], handlers: Record<string, Handler> = {}, restoring = false) {
    const calls = mockApi(handlers);
    const session = new TabSession();
    session.setSkipped(skipped);
    session.setRestoring(restoring);
    render(
      <QueryClientProvider client={new QueryClient()}>
        <MemoryRouter>
          <TabSessionProvider store={session}>
            <RestoreNotice />
          </TabSessionProvider>
        </MemoryRouter>
      </QueryClientProvider>,
    );
    return calls;
  }

  it('offers no retry for a tab whose folder is gone', () => {
    show([gone]);

    expect(screen.getByRole('status').textContent).toContain('/work/gone');
    expect(screen.queryByRole('button', { name: 'Retry' })).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'Dismiss' }));
    expect(screen.queryByRole('status')).toBeNull();
  });

  it('waits for the tabs that are still being opened', () => {
    show([unreachable], {}, true);

    const buttons = screen.getAllByRole<HTMLButtonElement>('button');
    expect(buttons.map((button) => [button.textContent, button.disabled])).toEqual([
      ['Connecting…', true],
      ['Close the tab', true],
      ['Dismiss', true],
    ]);
  });

  it('tries the tabs of an unreachable server again and goes away once they are open', async () => {
    const results: RestoredTabs[] = [
      { tabs: [], activeRepoId: null, skipped: [unreachable], groups: [], waiting: 0 },
      {
        tabs: [{ repoId: 'r1', view: 'history', groupId: null }],
        activeRepoId: 'r1',
        skipped: [],
        groups: [],
        waiting: 0,
      },
    ];
    const calls = show([gone, unreachable], {
      'POST /api/app-state/previous-tabs/restore': () => json(results.shift()),
    });

    fireEvent.click(screen.getByRole('button', { name: 'Retry' }));
    await waitFor(() => {
      expect(screen.getByRole('status').textContent).not.toContain('/work/gone');
    });
    expect(screen.getByRole('status').textContent).toContain('ssh://server.test/work/app');

    fireEvent.click(await screen.findByRole('button', { name: 'Retry' }));
    await waitFor(() => {
      expect(screen.queryByRole('status')).toBeNull();
    });
    expect(calls).toHaveLength(2);
  });

  it('closes the tabs of an unreachable server for good', async () => {
    const calls = show([unreachable], {
      'DELETE /api/app-state/previous-tabs': () => new Response(null, { status: 204 }),
    });

    fireEvent.click(screen.getByRole('button', { name: 'Close the tab' }));

    await waitFor(() => {
      expect(screen.queryByRole('status')).toBeNull();
    });
    expect(calls).toEqual(['DELETE /api/app-state/previous-tabs']);
  });
});
