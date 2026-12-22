import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { createMemoryRouter, RouterProvider } from 'react-router';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { RepositoryInfo } from '../api/repositories';
import { RepositoryStatesProvider } from '../app/RepositoryStatesProvider';
import { EditBuffersProvider } from '../edit/EditBuffersProvider';
import { TabSession } from '../tabs/tabSession';
import { TabSessionProvider } from '../tabs/TabSessionProvider';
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
    const router = createMemoryRouter([{ path: '*', element: <TitleBar /> }], {
      initialEntries: ['/repo/first/changes'],
    });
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
});
