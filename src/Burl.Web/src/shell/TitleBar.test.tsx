import { QueryClient, QueryClientProvider, useQuery } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import type { ReactNode } from 'react';
import { createMemoryRouter, RouterProvider } from 'react-router';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { queryKeys } from '../api/queryKeys';
import type { RepositoryInfo } from '../api/repositories';
import { RepositoryStatesProvider } from '../app/RepositoryStatesProvider';
import { EditBuffersProvider } from '../edit/EditBuffersProvider';
import { KeyboardProvider } from '../keyboard/KeyboardProvider';
import { noOverrides } from '../keyboard/keymap';
import { TabSession } from '../tabs/tabSession';
import { TabSessionProvider } from '../tabs/TabSessionProvider';
import { answerLater } from '../test/answerLater';
import { json, mockApi, problem } from '../test/mockApi';
import { startState } from './startRequest';
import { TitleBar } from './TitleBar';

function repository(name: string): RepositoryInfo {
  return {
    id: name,
    location: `/work/${name}`,
    workingTree: `/work/${name}`,
    remote: null,
    isBare: false,
  } as RepositoryInfo;
}

/** Shows the title bar, and `view` as the open tab, at the changes of the repository `first`. */
function show(session: TabSession, view?: ReactNode) {
  const router = createMemoryRouter(
    [
      {
        path: '*',
        element: (
          <KeyboardProvider overrides={noOverrides}>
            <TitleBar />
            {view}
          </KeyboardProvider>
        ),
      },
    ],
    { initialEntries: ['/repo/first/changes'] },
  );
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <EditBuffersProvider>
        <RepositoryStatesProvider>
          <TabSessionProvider store={session}>
            <RouterProvider router={router} />
          </TabSessionProvider>
        </RepositoryStatesProvider>
      </EditBuffersProvider>
    </QueryClientProvider>,
  );
  return router;
}

describe('TitleBar', () => {
  afterEach(() => {
    cleanup();
    vi.unstubAllGlobals();
  });

  it('drops the tabs that were closed when another one of the group cannot be closed', async () => {
    const open = new Map(['first', 'second', 'third'].map((name) => [name, repository(name)]));
    mockApi({
      'GET /api/repos': () => json([...open.values()]),
      'DELETE /api/repos/first': () => {
        open.delete('first');
        return new Response(null, { status: 204 });
      },
      'DELETE /api/repos/second': () => problem(500, 'unexpected', 'The repository is busy.'),
    });
    const session = new TabSession();
    const group = session.createGroup('first');
    session.updateGroup(group, { name: 'Work' });
    session.regroup([{ repoId: 'second', groupId: group }]);
    const router = show(session);

    fireEvent.contextMenu(await screen.findByRole('button', { name: 'Group Work, 2 tabs' }));
    fireEvent.click(screen.getByRole('menuitem', { name: 'Close group' }));

    expect((await screen.findByRole('alert')).textContent).toContain('The repository is busy.');
    await waitFor(() => {
      expect(screen.queryByRole('link', { name: 'first' })).toBeNull();
    });
    expect(screen.getByRole('link', { name: 'second' })).toBeTruthy();
    expect(router.state.location.pathname).toBe('/repo/third/changes');
    expect(session.takeClosed()?.path).toBe('/work/first');
    expect(session.takeClosed()).toBeUndefined();
  });

  it('stays on the tab that was chosen while the open one closed', async () => {
    const open = new Map(['first', 'second', 'third'].map((name) => [name, repository(name)]));
    const closed = answerLater();
    mockApi({
      'GET /api/repos': () => json([...open.values()]),
      'DELETE /api/repos/first': async () => {
        await closed.released;
        open.delete('first');
        return new Response(null, { status: 204 });
      },
    });
    const router = show(new TabSession());

    fireEvent.click(await screen.findByRole('button', { name: 'Close first' }));
    fireEvent.click(screen.getByRole('link', { name: 'second' }));
    await waitFor(() => {
      expect(router.state.location.pathname).toBe('/repo/second/changes');
    });
    closed.release();

    await waitFor(() => {
      expect(screen.queryByRole('link', { name: 'first' })).toBeNull();
    });
    expect(router.state.location.pathname).toBe('/repo/second/changes');
  });

  it.each(['auxclick', 'click'])('closes a tab with the middle mouse button (%s)', async (type) => {
    const open = new Map(['first', 'second'].map((name) => [name, repository(name)]));
    mockApi({
      'GET /api/repos': () => json([...open.values()]),
      'DELETE /api/repos/second': () => {
        open.delete('second');
        return new Response(null, { status: 204 });
      },
    });
    const router = show(new TabSession());

    const link = await screen.findByRole('link', { name: 'second' });
    const press = (event: string, button: number) =>
      fireEvent(link, new MouseEvent(event, { bubbles: true, cancelable: true, button }));
    expect(press('mousedown', 1)).toBe(false);
    press('auxclick', 2);
    expect(press(type, 1)).toBe(false);

    await waitFor(() => {
      expect(screen.queryByRole('link', { name: 'second' })).toBeNull();
    });
    expect(screen.getByRole('link', { name: 'first' })).toBeTruthy();
    expect(router.state.location.pathname).toBe('/repo/first/changes');
  });

  it('closes a tab once and opens it again when the keys come while it closes', async () => {
    const open = new Map(['first', 'second'].map((name) => [name, repository(name)]));
    const closed = answerLater();
    let asked = 0;
    mockApi({
      'GET /api/repos': () => json([...open.values()]),
      'DELETE /api/repos/first': async () => {
        asked++;
        await closed.released;
        open.delete('first');
        return new Response(null, { status: 204 });
      },
    });
    const session = new TabSession();
    const router = show(session);
    await screen.findByRole('link', { name: 'first' });

    fireEvent.keyDown(document.body, { key: 'w', code: 'KeyW', ctrlKey: true });
    fireEvent.keyDown(document.body, { key: 'w', code: 'KeyW', ctrlKey: true });
    fireEvent.keyDown(document.body, { key: 'T', code: 'KeyT', ctrlKey: true, shiftKey: true });
    await waitFor(() => {
      expect(asked).toBe(1);
    });
    closed.release();

    await waitFor(() => {
      expect(router.state.location.state).toEqual(startState({ kind: 'reopen' }));
    });
    expect(asked).toBe(1);
    expect(session.takeReopening()).toEqual([{ path: '/work/first', view: undefined }]);
    expect(session.takeClosed()).toBeUndefined();
  });

  it.each([true, false])('ends the reads of a tab before it closes it (closes: %s)', async (closes) => {
    const open = new Map([['first', repository('first')]]);
    const reads: AbortSignal[] = [];
    let endedBefore: boolean[] = [];
    mockApi({
      'GET /api/repos': () => json([...open.values()]),
      'DELETE /api/repos/first': () => {
        endedBefore = reads.map((signal) => signal.aborted);
        if (!closes) {
          return problem(500, 'unexpected', 'The repository is busy.');
        }
        open.delete('first');
        return new Response(null, { status: 204 });
      },
    });
    function SlowView() {
      useQuery({
        queryKey: queryKeys.status('first'),
        queryFn: ({ signal }) => {
          reads.push(signal);
          return new Promise(() => undefined);
        },
      });
      return null;
    }
    show(new TabSession(), <SlowView />);

    fireEvent.click(await screen.findByRole('button', { name: 'Close first' }));

    await waitFor(() => {
      expect(endedBefore).toEqual([true]);
    });
    if (!closes) {
      await screen.findByRole('alert');
      await waitFor(() => {
        expect(reads.map((signal) => signal.aborted)).toEqual([true, false]);
      });
    }
  });

  it('moves the open tab and tells the server', async () => {
    let open = ['first', 'second', 'third'];
    const orders: string[][] = [];
    mockApi({
      'GET /api/repos': () => json(open.map(repository)),
      'PUT /api/repos/order': async (request) => {
        const { repoIds } = (await request.json()) as { repoIds: string[] };
        orders.push(repoIds);
        open = repoIds;
        return new Response(null, { status: 204 });
      },
    });
    const session = new TabSession();
    const group = session.createGroup('second');
    show(session);
    const names = () => screen.getAllByRole('link').map((link) => link.textContent);
    await screen.findByRole('link', { name: 'first' });

    press('PageDown');
    await waitFor(() => {
      expect(screen.getByRole('button', { name: 'Group Blue, 2 tabs' })).toBeTruthy();
    });
    press('PageDown');
    press('PageDown');
    await waitFor(() => {
      expect(session.layout().membership.get('first')).toBeUndefined();
    });
    press('PageDown');

    await waitFor(() => {
      expect(orders.at(-1)).toEqual(['second', 'third', 'first']);
    });
    expect(names().slice(0, 3)).toEqual(['second', 'third', 'first']);
    expect(session.layout().membership.get('second')).toBe(group);
  });

  it('puts the tabs back when the server does not take their order', async () => {
    mockApi({
      'GET /api/repos': () => json(['first', 'second'].map(repository)),
      'PUT /api/repos/order': () => problem(500, 'unexpected', 'It did not work.'),
    });
    show(new TabSession());
    await screen.findByRole('link', { name: 'first' });

    press('PageDown');

    expect((await screen.findByRole('alert')).textContent).toContain('It did not work.');
    await waitFor(() => {
      expect(
        screen
          .getAllByRole('link')
          .map((link) => link.textContent)
          .slice(0, 2),
      ).toEqual(['first', 'second']);
    });
  });
});

/** Presses the key with Ctrl and Shift. */
function press(key: 'PageUp' | 'PageDown') {
  fireEvent.keyDown(window, { key, code: key, ctrlKey: true, shiftKey: true });
}
