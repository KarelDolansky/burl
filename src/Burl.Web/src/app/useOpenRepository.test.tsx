import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { createMemoryRouter, Outlet, RouterProvider } from 'react-router';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { TabSession } from '../tabs/tabSession';
import { TabSessionProvider } from '../tabs/TabSessionProvider';
import { answerLater } from '../test/answerLater';
import { json, mockApi } from '../test/mockApi';
import { useOpenRepository } from './useOpenRepository';

const id = 'a1b2c3d4e5f60718';

function OpenButton() {
  const open = useOpenRepository();
  return (
    <button
      onClick={() => {
        open.mutate({ path: '/work/slow', view: 'history?ref=main' });
      }}
    >
      Open
    </button>
  );
}

/** A repository that answers when `answer` is called, opened from the start page. */
async function openSlowly() {
  const answered = answerLater();
  mockApi({
    'POST /api/repos/open': async () => {
      await answered.released;
      return json({ id });
    },
  });
  const session = new TabSession();
  const router = createMemoryRouter([
    {
      path: '/',
      element: <Outlet />,
      children: [
        { index: true, element: <OpenButton /> },
        { path: '*', element: null },
      ],
    },
  ]);
  const queryClient = new QueryClient();
  const refreshed = vi.spyOn(queryClient, 'invalidateQueries');
  render(
    <QueryClientProvider client={queryClient}>
      <TabSessionProvider store={session}>
        <RouterProvider router={router} />
      </TabSessionProvider>
    </QueryClientProvider>,
  );
  fireEvent.click(await screen.findByRole('button', { name: 'Open' }));
  return {
    router,
    session,
    answer: async () => {
      answered.release();
      await waitFor(() => {
        expect(refreshed).toHaveBeenCalledTimes(2);
      });
    },
  };
}

describe('useOpenRepository', () => {
  afterEach(() => {
    cleanup();
    vi.unstubAllGlobals();
  });

  it('shows the requested view of the repository', async () => {
    const { router, answer } = await openSlowly();

    await answer();

    await waitFor(() => {
      expect(router.state.location.pathname + router.state.location.search).toBe(
        `/repo/${id}/history?ref=main`,
      );
    });
  });

  it('leaves the user on the page they went to meanwhile and keeps the view for later', async () => {
    const { router, session, answer } = await openSlowly();

    await router.navigate('/repo/other/changes');
    await waitFor(() => {
      expect(screen.queryByRole('button', { name: 'Open' })).toBeNull();
    });
    await answer();

    await waitFor(() => {
      expect(session.view(id)).toBe('history?ref=main');
    });
    expect(router.state.location.pathname).toBe('/repo/other/changes');
  });
});
