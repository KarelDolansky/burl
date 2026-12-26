import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { appEventsUrl } from '../api/appInfo';
import { FakeEventSource } from '../test/fakeEventSource';
import { json, mockApi } from '../test/mockApi';
import { EditBuffers } from './editBuffers';
import { EditBuffersProvider } from './EditBuffersProvider';
import { QuitGuard } from './QuitGuard';

const disk = { text: 'one\n', hash: 'h1', encoding: 'utf-8', hasByteOrderMark: false };

function setup() {
  const reports: boolean[] = [];
  const calls = mockApi({
    'PUT /api/app/unsaved-changes': async (request) => {
      reports.push(((await request.json()) as { hasUnsavedChanges: boolean }).hasUnsavedChanges);
      return new Response(null, { status: 204 });
    },
    'POST /api/app/close': () => new Response(null, { status: 204 }),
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
  store.sync('r1', 'a.txt', disk);
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <EditBuffersProvider store={store}>
        <QuitGuard />
      </EditBuffersProvider>
    </QueryClientProvider>,
  );
  const events = () => {
    const source = FakeEventSource.open.find((candidate) => candidate.url === appEventsUrl);
    if (source === undefined) {
      throw new Error('No app event stream.');
    }
    return source;
  };
  return { store, reports, calls, events };
}

describe('QuitGuard', () => {
  afterEach(() => {
    cleanup();
    vi.unstubAllGlobals();
  });

  it('reports unsaved changes to the host and asks before the window closes', async () => {
    const { store, reports, calls, events } = setup();
    act(() => {
      store.edit('r1', 'a.txt', 'two\n');
    });
    await waitFor(() => {
      expect(reports).toEqual([false, true]);
    });

    act(() => {
      events().emit('close-requested');
    });

    const dialog = await screen.findByRole('alertdialog', { name: 'Quit Burl: save your changes?' });
    expect(dialog.textContent).toContain('example: a.txt');
    fireEvent.click(screen.getByRole('button', { name: 'Discard' }));
    await waitFor(() => {
      expect(calls).toContain('POST /api/app/close');
    });
    expect(store.hasUnsavedChanges()).toBe(false);
  });

  it('keeps the window open when the user cancels', async () => {
    const { store, calls, events } = setup();
    act(() => {
      store.edit('r1', 'a.txt', 'two\n');
    });

    act(() => {
      events().emit('close-requested');
    });
    fireEvent.click(await screen.findByRole('button', { name: 'Cancel' }));

    expect(screen.queryByRole('alertdialog')).toBeNull();
    expect(calls).not.toContain('POST /api/app/close');
    expect(store.hasUnsavedChanges()).toBe(true);
  });

  it('closes at once when the edits were saved before the request arrived', async () => {
    const { calls, events } = setup();

    act(() => {
      events().emit('close-requested');
    });

    await waitFor(() => {
      expect(calls).toContain('POST /api/app/close');
    });
    expect(screen.queryByRole('alertdialog')).toBeNull();
  });
});
