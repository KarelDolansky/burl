import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { createMemoryRouter, Outlet, RouterProvider } from 'react-router';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { TabSession } from '../tabs/tabSession';
import { TabSessionProvider } from '../tabs/TabSessionProvider';
import { answerLater } from '../test/answerLater';
import { json, mockApi, problem } from '../test/mockApi';
import { useOpenRepository } from './useOpenRepository';

const id = 'a1b2c3d4e5f60718';

function OpenButton() {
  const open = useOpenRepository();
  return (
    <>
      <button
        onClick={() => {
          open.mutate({ path: '/work/slow', view: 'history?ref=main' });
        }}
      >
        Open
      </button>
      {open.error !== null && <p role="alert">{open.error.message}</p>}
    </>
  );
}

/** Asks for a repository on the start page; the answer comes when `answer` is called. */
async function openSlowly(response = () => json({ id })) {
  const { released, release } = answerLater();
  mockApi({
    'POST /api/repos/open': async () => {
      await released;
      return response();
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
  render(
    <QueryClientProvider client={new QueryClient()}>
      <TabSessionProvider store={session}>
        <RouterProvider router={router} />
      </TabSessionProvider>
    </QueryClientProvider>,
  );
  fireEvent.click(await screen.findByRole('button', { name: 'Open' }));
  const leave = async () => {
    await router.navigate('/repo/other/changes');
    await waitFor(() => {
      expect(screen.queryByRole('button')).toBeNull();
    });
  };
  return { router, session, answer: release, leave };
}

const refused = () => problem(404, 'not-a-repository', "'/work/slow' is not inside a git repository.");

describe('useOpenRepository', () => {
  afterEach(() => {
    cleanup();
    vi.unstubAllGlobals();
  });

  it('shows the requested view of the repository', async () => {
    const { router, answer } = await openSlowly();

    answer();

    await waitFor(() => {
      expect(router.state.location.pathname + router.state.location.search).toBe(
        `/repo/${id}/history?ref=main`,
      );
    });
  });

  it('leaves the user on the page they went to meanwhile and keeps the view for later', async () => {
    const { router, session, answer, leave } = await openSlowly();

    await leave();
    answer();

    await waitFor(() => {
      expect(session.view(id)).toBe('history?ref=main');
    });
    expect(router.state.location.pathname).toBe('/repo/other/changes');
  });

  it('keeps a failure for the page the user went to meanwhile', async () => {
    const { session, answer, leave } = await openSlowly(refused);

    await leave();
    answer();

    await waitFor(() => {
      expect(session.openFailures().map((error) => error.message)).toEqual([
        "'/work/slow' is not inside a git repository.",
      ]);
    });
  });

  it('leaves a failure to the page that asked', async () => {
    const { session, answer } = await openSlowly(refused);

    answer();

    await screen.findByRole('alert');
    expect(session.openFailures()).toEqual([]);
  });
});
