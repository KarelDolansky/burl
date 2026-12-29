import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { appEventsUrl } from '../api/appInfo';
import { queryKeys } from '../api/queryKeys';
import type { UpdateStatus } from '../api/updates';
import { EditBuffers } from '../edit/editBuffers';
import { EditBuffersProvider } from '../edit/EditBuffersProvider';
import { FakeEventSource } from '../test/fakeEventSource';
import { json, mockApi, problem } from '../test/mockApi';
import { CheckForUpdatesButton } from './CheckForUpdatesButton';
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
  checkResponse?: () => Promise<Response>,
) {
  let status = initial;
  const calls = mockApi({
    'GET /api/app/update': () => json(status),
    'POST /api/app/update/restart': restartResponse,
    'POST /api/app/update/check': checkResponse ?? (() => json(status)),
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
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const show = () =>
    render(
      <QueryClientProvider client={client}>
        <EditBuffersProvider store={store}>
          <UpdateBanner />
          <CheckForUpdatesButton className="" />
        </EditBuffersProvider>
      </QueryClientProvider>,
    );
  const { unmount } = show();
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
  /** Waits until the window has drawn this state, also when it shows nothing. */
  const drawn = async (expected: Partial<UpdateStatus>) => {
    await waitFor(() => {
      expect(client.getQueryData(queryKeys.update)).toMatchObject(expected);
    });
    await act(async () => {
      await Promise.resolve();
    });
  };
  const showAgain = () => {
    unmount();
    show();
  };
  return { store, calls, change, drawn, showAgain };
}

describe('UpdateBanner', () => {
  afterEach(() => {
    cleanup();
    vi.unstubAllGlobals();
  });

  it('shows nothing while no newer release is known', async () => {
    const { drawn } = setup(idle);

    await drawn(idle);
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

  it('checks when asked and says that this is the newest version', async () => {
    const { calls } = setup(idle);

    fireEvent.click(screen.getByRole('button', { name: 'Check for updates' }));

    const banner = await screen.findByRole('status', { name: 'Update' });
    await waitFor(() => {
      expect(banner.textContent).toContain('Burl 1.0.0 is the newest version.');
    });
    expect(calls).toContain('POST /api/app/update/check');
    fireEvent.click(screen.getByRole('button', { name: 'Close' }));
    await waitFor(() => {
      expect(screen.queryByRole('status', { name: 'Update' })).toBeNull();
    });
  });

  it('shows a check while it runs and starts no second one', async () => {
    let answer: (response: Response) => void = () => undefined;
    const { calls } = setup(
      idle,
      undefined,
      () =>
        new Promise((resolve) => {
          answer = resolve;
        }),
    );

    fireEvent.click(screen.getByRole('button', { name: 'Check for updates' }));

    const button = await screen.findByRole<HTMLButtonElement>('button', { name: 'Checking…' });
    expect(button.disabled).toBe(true);
    const banner = await screen.findByRole('status', { name: 'Update' });
    expect(banner.textContent).toBe('Checking for updates…');
    expect(calls.filter((call) => call === 'POST /api/app/update/check')).toHaveLength(1);

    answer(json({ ...idle, availableVersion: '1.1.0' }));
    await waitFor(() => {
      expect(banner.textContent).toContain('Version 1.1.0 is available.');
    });
    expect(screen.getByRole('button', { name: 'Restart to update' })).toBeDefined();
  });

  it('offers a postponed version again after a check', async () => {
    setup({ ...idle, availableVersion: '1.1.0' });
    fireEvent.click(await screen.findByRole('button', { name: 'Later' }));
    expect(screen.queryByRole('status', { name: 'Update' })).toBeNull();

    fireEvent.click(screen.getByRole('button', { name: 'Check for updates' }));
    fireEvent.click(await screen.findByRole('button', { name: 'Later' }));
    await waitFor(() => {
      expect(screen.queryByRole('status', { name: 'Update' })).toBeNull();
    });

    fireEvent.click(screen.getByRole('button', { name: 'Check for updates' }));
    expect(await screen.findByRole('button', { name: 'Restart to update' })).toBeDefined();
  });

  it('keeps a postponed version hidden while the host checks in the background', async () => {
    const { change, drawn } = setup({ ...idle, availableVersion: '1.1.0' });
    fireEvent.click(await screen.findByRole('button', { name: 'Later' }));

    change({ ...idle, availableVersion: '1.1.0', phase: 'Checking' });

    await drawn({ phase: 'Checking' });
    expect(screen.queryByRole('status', { name: 'Update' })).toBeNull();
  });

  it('keeps a closed answer closed when the window is drawn again', async () => {
    const { drawn, showAgain } = setup(idle);
    fireEvent.click(screen.getByRole('button', { name: 'Check for updates' }));
    fireEvent.click(await screen.findByRole('button', { name: 'Close' }));

    showAgain();

    await drawn(idle);
    expect(screen.queryByRole('status', { name: 'Update' })).toBeNull();
  });

  it('says why a check failed, and only when it was asked for', async () => {
    const failed = { ...idle, error: 'Checking for updates failed: offline' };
    const { drawn } = setup(failed);
    await drawn(failed);
    expect(screen.queryByRole('status', { name: 'Update' })).toBeNull();

    fireEvent.click(screen.getByRole('button', { name: 'Check for updates' }));

    await waitFor(() => {
      expect(screen.getByRole('status', { name: 'Update' }).textContent).toContain(
        'Checking for updates failed: offline',
      );
    });
  });

  it('says when the host does not answer a check', async () => {
    setup(idle, undefined, () => Promise.reject(new TypeError('Failed to fetch')));

    fireEvent.click(screen.getByRole('button', { name: 'Check for updates' }));

    await waitFor(() => {
      expect(screen.getByRole('status', { name: 'Update' }).textContent).toContain('Failed to fetch');
    });
    expect(screen.getByRole('status', { name: 'Update' }).textContent).not.toContain('newest version');
  });

  it('says that a development build does not update itself', async () => {
    setup({ ...idle, supported: false, currentVersion: null });

    fireEvent.click(screen.getByRole('button', { name: 'Check for updates' }));

    await waitFor(() => {
      expect(screen.getByRole('status', { name: 'Update' }).textContent).toContain(
        'This build of Burl does not update itself.',
      );
    });
  });

  it('shows why updating failed, but not beside a version found later', async () => {
    const { change } = setup({ ...idle, availableVersion: '1.1.0' }, () =>
      problem(409, 'no-update', 'No newer release is available, or an update is already under way.'),
    );

    fireEvent.click(await screen.findByRole('button', { name: 'Restart to update' }));

    await waitFor(() => {
      expect(screen.getByRole('status', { name: 'Update' }).textContent).toContain(
        'No newer release is available',
      );
    });

    change({ ...idle, availableVersion: '1.2.0' });
    await waitFor(() => {
      expect(screen.getByRole('status', { name: 'Update' }).textContent).toContain(
        'Version 1.2.0 is available.',
      );
    });
    expect(screen.getByRole('status', { name: 'Update' }).textContent).not.toContain('No newer release');
  });
});
