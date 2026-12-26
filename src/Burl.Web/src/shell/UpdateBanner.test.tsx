import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { appEventsUrl } from '../api/appInfo';
import type { UpdateStatus } from '../api/updates';
import { EditBuffers } from '../edit/editBuffers';
import { EditBuffersProvider } from '../edit/EditBuffersProvider';
import { FakeEventSource } from '../test/fakeEventSource';
import { json, mockApi, problem } from '../test/mockApi';
import { UpdateBanner } from './UpdateBanner';

const idle: UpdateStatus = {
  supported: true,
  currentVersion: '1.0.0',
  availableVersion: null,
  phase: 'Idle',
  downloadProgress: null,
  error: null,
};

function setup(
  initial: UpdateStatus,
  restartResponse: () => Response = () => new Response(null, { status: 202 }),
) {
  let status = initial;
  const calls = mockApi({
    'GET /api/app/update': () => json(status),
    'POST /api/app/update/restart': restartResponse,
    'GET /api/repos': () =>
      json([
        {
          id: 'r1',
          workingTree: '/work/example',
          gitDirectory: '/work/example/.git',
          location: '/work/example',
          remote: null,
          isBare: false,
          isPartialClone: false,
          keepsReflog: true,
          trust: { trusted: false, reason: null },
        },
      ]),
  });
  const store = new EditBuffers();
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <EditBuffersProvider store={store}>
        <UpdateBanner />
      </EditBuffersProvider>
    </QueryClientProvider>,
  );
  const change = (next: UpdateStatus) => {
    status = next;
    const source = FakeEventSource.open.find((candidate) => candidate.url === appEventsUrl);
    if (source === undefined) {
      throw new Error('No app event stream.');
    }
    act(() => {
      source.emit('update-changed');
    });
  };
  return { store, calls, change };
}

describe('UpdateBanner', () => {
  afterEach(() => {
    cleanup();
    vi.unstubAllGlobals();
  });

  it('shows nothing while no newer release is known', async () => {
    const { calls } = setup(idle);

    await waitFor(() => {
      expect(calls).toContain('GET /api/app/update');
    });
    expect(screen.queryByRole('status', { name: 'Update' })).toBeNull();
  });

  it('offers a release found later and restarts only when asked', async () => {
    const { calls, change } = setup(idle);
    await waitFor(() => {
      expect(calls).toContain('GET /api/app/update');
    });

    change({ ...idle, availableVersion: '1.1.0' });

    const banner = await screen.findByRole('status', { name: 'Update' });
    expect(banner.textContent).toContain('Version 1.1.0 is available.');
    expect(calls).not.toContain('POST /api/app/update/restart');
    fireEvent.click(screen.getByRole('button', { name: 'Restart to update' }));
    await waitFor(() => {
      expect(calls).toContain('POST /api/app/update/restart');
    });
  });

  it('shows the download progress and the restart', async () => {
    const { change } = setup({
      ...idle,
      availableVersion: '1.1.0',
      phase: 'Downloading',
      downloadProgress: 40,
    });

    const progress = await screen.findByRole('progressbar', { name: 'Downloading version 1.1.0' });
    expect(progress.getAttribute('value')).toBe('40');
    expect(screen.queryByRole('button', { name: 'Restart to update' })).toBeNull();

    change({ ...idle, availableVersion: '1.1.0', phase: 'Restarting', downloadProgress: 100 });

    await waitFor(() => {
      expect(screen.getByRole('status', { name: 'Update' }).textContent).toBe(
        'Restarting to update to version 1.1.0…',
      );
    });
  });

  it('asks about unsaved edits before restarting', async () => {
    const { store, calls } = setup({ ...idle, availableVersion: '1.1.0' });
    act(() => {
      store.sync('r1', 'a.txt', { text: 'one\n', hash: 'h1', encoding: 'utf-8', hasByteOrderMark: false });
      store.edit('r1', 'a.txt', 'two\n');
    });

    fireEvent.click(await screen.findByRole('button', { name: 'Restart to update' }));
    const dialog = await screen.findByRole('alertdialog', { name: 'Restart to update: save your changes?' });
    expect(dialog.textContent).toContain('example: a.txt');
    fireEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    expect(calls).not.toContain('POST /api/app/update/restart');

    fireEvent.click(screen.getByRole('button', { name: 'Restart to update' }));
    fireEvent.click(await screen.findByRole('button', { name: 'Discard' }));
    await waitFor(() => {
      expect(calls).toContain('POST /api/app/update/restart');
    });
    expect(store.hasUnsavedChanges()).toBe(false);
  });

  it('hides the offer of that version when postponed', async () => {
    const { change } = setup({ ...idle, availableVersion: '1.1.0' });

    fireEvent.click(await screen.findByRole('button', { name: 'Later' }));
    expect(screen.queryByRole('status', { name: 'Update' })).toBeNull();

    change({ ...idle, availableVersion: '1.2.0' });
    expect((await screen.findByRole('status', { name: 'Update' })).textContent).toContain('Version 1.2.0');
  });

  it('shows why updating failed', async () => {
    setup({ ...idle, availableVersion: '1.1.0' }, () =>
      problem(409, 'no-update', 'No newer release is available, or an update is already under way.'),
    );

    fireEvent.click(await screen.findByRole('button', { name: 'Restart to update' }));

    await waitFor(() => {
      expect(screen.getByRole('status', { name: 'Update' }).textContent).toContain(
        'No newer release is available',
      );
    });
  });
});
