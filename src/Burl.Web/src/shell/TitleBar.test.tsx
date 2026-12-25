import { QueryClient, QueryClientProvider, useQuery } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import type { ReactNode } from 'react';
import { createMemoryRouter, RouterProvider } from 'react-router';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { queryKeys } from '../api/queryKeys';
import type { RepositoryInfo } from '../api/repositories';
import { RepositoryStatesProvider } from '../app/RepositoryStatesProvider';
import { EditBuffersProvider } from '../edit/EditBuffersProvider';
import { TabSession } from '../tabs/tabSession';
import { TabSessionProvider } from '../tabs/TabSessionProvider';
import { answerLater } from '../test/answerLater';
import { json, mockApi, problem } from '../test/mockApi';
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
          <>
            <TitleBar />
            {view}
          </>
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
    session.addToGroup('second', group);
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
});
