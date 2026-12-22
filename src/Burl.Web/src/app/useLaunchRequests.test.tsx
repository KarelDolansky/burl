import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, cleanup, renderHook, waitFor } from '@testing-library/react';
import type { ReactNode } from 'react';
import { MemoryRouter, useLocation } from 'react-router';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { LaunchRequest } from '../api/appInfo';
import { TabSession } from '../tabs/tabSession';
import { TabSessionProvider } from '../tabs/TabSessionProvider';
import { json, mockApi, problem } from '../test/mockApi';
import { useLaunchRequests } from './useLaunchRequests';

function request(path: string, isExplicit = true): LaunchRequest {
  return { path, isExplicit, target: null, history: null, files: null, compare: null };
}

describe('useLaunchRequests', () => {
  afterEach(() => {
    cleanup();
    vi.unstubAllGlobals();
  });

  function launch(requests: LaunchRequest[]) {
    mockApi({
      'POST /api/app/launch-requests/take': () => json(requests),
      'POST /api/repos/open': async (call) => {
        const { path } = (await call.json()) as { path: string };
        return path.startsWith('/work/')
          ? json({ id: path.slice('/work/'.length) })
          : problem(404, 'not-a-repository', `'${path}' is not inside a git repository.`);
      },
      'POST /api/app-state/previous-tabs/restore-at-startup': () =>
        json({ tabs: [], activeRepoId: null, skipped: [], groups: [] }),
    });
    const wrapper = ({ children }: { children: ReactNode }) => (
      <QueryClientProvider client={new QueryClient()}>
        <MemoryRouter>
          <TabSessionProvider store={new TabSession()}>{children}</TabSessionProvider>
        </MemoryRouter>
      </QueryClientProvider>
    );
    return renderHook(() => ({ launch: useLaunchRequests(), path: useLocation().pathname }), { wrapper });
  }

  it('opens the other repositories when some cannot be opened, and lets each failure be dismissed', async () => {
    const { result } = launch([request('/gone/a'), request('/work/r1'), request('/gone/b')]);

    await waitFor(() => {
      expect(result.current.path).toBe('/repo/r1/changes');
    });
    expect(result.current.launch.errors.map((error) => error.message)).toEqual([
      "'/gone/a' is not inside a git repository.",
      "'/gone/b' is not inside a git repository.",
    ]);

    const [first] = result.current.launch.errors;
    act(() => {
      result.current.launch.dismiss(first as Error);
    });
    expect(result.current.launch.errors.map((error) => error.message)).toEqual([
      "'/gone/b' is not inside a git repository.",
    ]);
  });

  it('says nothing about a current directory outside a repository', async () => {
    const { result } = launch([request('/home/example', false), request('/work/r1')]);

    await waitFor(() => {
      expect(result.current.path).toBe('/repo/r1/changes');
    });
    expect(result.current.launch.errors).toEqual([]);
  });
});
