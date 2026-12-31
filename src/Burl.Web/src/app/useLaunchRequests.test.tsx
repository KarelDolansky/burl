import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, cleanup, renderHook, waitFor } from '@testing-library/react';
import type { ReactNode } from 'react';
import { MemoryRouter, useLocation, useNavigate } from 'react-router';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { LaunchRequest } from '../api/appInfo';
import type { RestoredTabs, SavedTabs } from '../api/appState';
import { TabSession } from '../tabs/tabSession';
import { TabSessionProvider } from '../tabs/TabSessionProvider';
import { json, mockApi, problem } from '../test/mockApi';
import { useLaunchRequests } from './useLaunchRequests';

function request(path: string, isExplicit = true): LaunchRequest {
  return { path, isExplicit, target: null, history: null, files: null, compare: null };
}

const nothingRestored: RestoredTabs = { tabs: [], activeRepoId: null, skipped: [], groups: [], waiting: 0 };
const restoredTab: RestoredTabs = {
  ...nothingRestored,
  tabs: [{ repoId: 'r1', view: 'history', groupId: null }],
  activeRepoId: 'r1',
};

describe('useLaunchRequests', () => {
  afterEach(() => {
    cleanup();
    vi.unstubAllGlobals();
  });

  function launch(
    requests: LaunchRequest[],
    restored: Promise<RestoredTabs> = Promise.resolve(nothingRestored),
    slow: Promise<RestoredTabs> = Promise.reject(new Error('Nothing is waiting.')),
    {
      saved = { tabs: [], groups: [] },
      session = new TabSession(),
    }: { saved?: SavedTabs; session?: TabSession } = {},
  ) {
    slow.catch(() => undefined);
    mockApi({
      'POST /api/app/launch-requests/take': () => json(requests),
      'POST /api/repos/open': async (call) => {
        const { path } = (await call.json()) as { path: string };
        return path.startsWith('/work/')
          ? json({ id: path.slice('/work/'.length) })
          : problem(404, 'not-a-repository', `'${path}' is not inside a git repository.`);
      },
      'GET /api/app-state/tabs': () => json(saved),
      'POST /api/app-state/previous-tabs/restore-at-startup': async () => json(await restored),
      'POST /api/app-state/previous-tabs/restore': async () => json(await slow),
    });
    const wrapper = ({ children }: { children: ReactNode }) => (
      <QueryClientProvider client={new QueryClient()}>
        <MemoryRouter>
          <TabSessionProvider store={session}>{children}</TabSessionProvider>
        </MemoryRouter>
      </QueryClientProvider>
    );
    const { result } = renderHook(
      () => {
        useLaunchRequests();
        return { path: useLocation().pathname, navigate: useNavigate() };
      },
      { wrapper },
    );
    return { result, session };
  }

  it('opens the other repositories when some cannot be opened, and lets each failure be dismissed', async () => {
    const { result, session } = launch([request('/gone/a'), request('/work/r1'), request('/gone/b')]);

    await waitFor(() => {
      expect(result.current.path).toBe('/repo/r1/changes');
    });
    expect(session.openFailures().map((error) => error.message)).toEqual([
      "'/gone/a' is not inside a git repository.",
      "'/gone/b' is not inside a git repository.",
    ]);

    const [first] = session.openFailures();
    session.dismissOpenFailure(first as Error);
    expect(session.openFailures().map((error) => error.message)).toEqual([
      "'/gone/b' is not inside a git repository.",
    ]);
  });

  it('shows the active tab of the last session', async () => {
    const { result } = launch([], Promise.resolve(restoredTab));

    await waitFor(() => {
      expect(result.current.path).toBe('/repo/r1/history');
    });
  });

  it('gives the open tabs their views and groups back when the page is loaded again', async () => {
    const session = new TabSession();
    session.setView('r1', 'history');
    const group = { id: 'g1', name: 'Work', color: 1, collapsed: true };
    launch([], undefined, undefined, {
      saved: {
        tabs: [
          { repoId: 'r1', view: 'changes', groupId: 'g1' },
          { repoId: 'r2', view: 'branches', groupId: 'g1' },
          { repoId: 'r3', view: null, groupId: null },
        ],
        groups: [group],
      },
      session,
    });

    await waitFor(() => {
      expect(session.isStartupSettled()).toBe(true);
    });
    expect(session.view('r1')).toBe('history');
    expect(session.view('r2')).toBe('branches');
    expect([...session.layout().membership]).toEqual([
      ['r1', 'g1'],
      ['r2', 'g1'],
    ]);
    expect([...session.layout().groups.values()]).toEqual([group]);
  });

  it('leaves the user on the page they went to while the last session was restored', async () => {
    let finish: (restored: RestoredTabs) => void = () => undefined;
    const promise = new Promise<RestoredTabs>((resolve) => {
      finish = resolve;
    });
    const { result } = launch([], promise);
    await act(async () => {
      await result.current.navigate('/settings');
    });

    await act(async () => {
      finish(restoredTab);
      await promise;
      await new Promise((done) => setTimeout(done, 50));
    });

    expect(result.current.path).toBe('/settings');
  });

  describe('with tabs on a server', () => {
    const unreached = {
      path: 'ssh://server.test/srv/app',
      reason: 'No answer.',
      canRetry: true,
      damagedHead: null,
    };
    const gone = {
      path: '/work/gone',
      reason: 'The folder no longer exists.',
      canRetry: false,
      damagedHead: null,
    };

    function slowServer() {
      let answer: (restored: RestoredTabs) => void = () => undefined;
      const promise = new Promise<RestoredTabs>((resolve) => {
        answer = resolve;
      });
      return { promise, answer };
    }

    it('shows and saves the other tabs before the server answers', async () => {
      const server = slowServer();
      const { result, session } = launch(
        [],
        Promise.resolve({ ...restoredTab, skipped: [gone], waiting: 1 }),
        server.promise,
      );
      await waitFor(() => {
        expect(result.current.path).toBe('/repo/r1/history');
      });
      await waitFor(() => {
        expect(session.isStartupSettled()).toBe(true);
      });
      expect(session.isRestoring()).toBe(true);

      server.answer({ ...nothingRestored, skipped: [unreached] });

      await waitFor(() => {
        expect(session.isRestoring()).toBe(false);
      });
      expect(session.skipped()).toEqual([gone, unreached]);
      expect(result.current.path).toBe('/repo/r1/history');
    });

    it('lists a tab once whose drive is missing in both steps, and not at all once it opened', async () => {
      const missing = (path: string) => ({
        path,
        reason: 'The drive is not connected.',
        canRetry: true,
        damagedHead: null,
      });
      const { session } = launch(
        [],
        Promise.resolve({
          ...restoredTab,
          skipped: [missing('/media/one'), gone, missing('/media/two')],
          waiting: 1,
        }),
        Promise.resolve({
          ...nothingRestored,
          tabs: [{ repoId: 'r2', view: null, groupId: null }],
          skipped: [missing('/media/two'), unreached],
        }),
      );

      await waitFor(() => {
        expect(session.skipped()).toEqual([gone, missing('/media/two'), unreached]);
      });
    });

    it('leaves the view and the group of a tab that the user opened meanwhile', async () => {
      const server = slowServer();
      const { session } = launch([], Promise.resolve({ ...restoredTab, waiting: 2 }), server.promise);
      await waitFor(() => {
        expect(session.isStartupSettled()).toBe(true);
      });
      session.setView('r2', 'files');

      server.answer({
        ...nothingRestored,
        tabs: ['r2', 'r3'].map((repoId) => ({ repoId, view: 'branches', groupId: 'g1' })),
        groups: [{ id: 'g1', name: 'Work', color: 1, collapsed: false }],
      });

      await waitFor(() => {
        expect(session.view('r3')).toBe('branches');
      });
      expect(session.view('r2')).toBe('files');
      expect([...session.layout().membership]).toEqual([['r3', 'g1']]);
    });

    it('shows the active tab once its server answers', async () => {
      const server = slowServer();
      const { result, session } = launch(
        [],
        Promise.resolve({ ...restoredTab, activeRepoId: null, waiting: 1 }),
        server.promise,
      );
      await waitFor(() => {
        expect(session.view('r1')).toBe('history');
      });
      expect(result.current.path).toBe('/');

      server.answer({
        ...nothingRestored,
        tabs: [{ repoId: 'r2', view: 'branches', groupId: null }],
        activeRepoId: 'r2',
      });

      await waitFor(() => {
        expect(result.current.path).toBe('/repo/r2/branches');
      });
    });

    it('shows another tab when the server of the active one does not answer', async () => {
      const { result } = launch(
        [],
        Promise.resolve({ ...restoredTab, activeRepoId: null, waiting: 1 }),
        Promise.resolve({ ...nothingRestored, skipped: [unreached] }),
      );

      await waitFor(() => {
        expect(result.current.path).toBe('/repo/r1/history');
      });
    });
  });

  it('says nothing about a current directory outside a repository', async () => {
    const { result, session } = launch([request('/home/example', false), request('/work/r1')]);

    await waitFor(() => {
      expect(result.current.path).toBe('/repo/r1/changes');
    });
    expect(session.openFailures()).toEqual([]);
  });
});
