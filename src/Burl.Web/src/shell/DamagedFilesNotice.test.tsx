import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { appEventsUrl, type DamagedFile } from '../api/appInfo';
import { FakeEventSource } from '../test/fakeEventSource';
import { json, mockApi } from '../test/mockApi';
import { DamagedFilesNotice } from './DamagedFilesNotice';

describe('DamagedFilesNotice', () => {
  afterEach(() => {
    cleanup();
    vi.unstubAllGlobals();
  });

  it('shows a file found damaged later, until it is dismissed', async () => {
    let files: DamagedFile[] = [];
    const calls = mockApi({
      'GET /api/app/damaged-files': () => json(files),
      'DELETE /api/app/damaged-files': () => new Response(null, { status: 204 }),
    });
    render(
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
        <DamagedFilesNotice />
      </QueryClientProvider>,
    );
    await waitFor(() => {
      expect(calls).toContain('GET /api/app/damaged-files');
    });
    expect(screen.queryByRole('status', { name: 'Damaged files' })).toBeNull();

    files = [
      { path: '/config/trust.json', keptAs: '/config/trust.json.damaged', reason: 'Not JSON.', leftOut: [] },
    ];
    act(() => {
      FakeEventSource.open.find((source) => source.url === appEventsUrl)?.emit('damaged-files-changed');
    });

    const notice = await screen.findByRole('status', { name: 'Damaged files' });
    expect(notice.textContent).toContain(
      '/config/trust.json: its defaults are used (kept as /config/trust.json.damaged)',
    );

    fireEvent.click(screen.getByRole('button', { name: 'Dismiss' }));
    await waitFor(() => {
      expect(screen.queryByRole('status', { name: 'Damaged files' })).toBeNull();
    });
    expect(calls).toContain('DELETE /api/app/damaged-files');
  });

  it('names the values that were left out of a file', async () => {
    const leftOut = [
      '$.Preferences.Theme',
      '$.SavedRepositories[2]',
      '$.SavedRepositories[2]',
      "$.KeyboardShortcuts.Overrides['view.changes']",
      '$.GitHub.UseCliSignIn',
      '$.GitHub',
      '$.Editor',
    ];
    mockApi({
      'GET /api/app/damaged-files': () =>
        json([
          {
            path: '/config/settings.json',
            keptAs: null,
            reason: 'Two values.',
            leftOut: leftOut.slice(0, 3),
          },
          { path: '/state/app-state.json', keptAs: null, reason: 'Many.', leftOut },
        ]),
    });
    render(
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
        <DamagedFilesNotice />
      </QueryClientProvider>,
    );

    const items = await screen.findAllByRole('listitem');
    expect(items.map((item) => item.textContent.trim())).toEqual([
      '/config/settings.json: left out Preferences.Theme, a part of SavedRepositories',
      "/state/app-state.json: left out Preferences.Theme, a part of SavedRepositories, KeyboardShortcuts.Overrides['view.changes'] and 2 more",
    ]);
  });
});
