import { QueryClient, QueryClientProvider, type QueryKey } from '@tanstack/react-query';
import { act, renderHook } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, describe, expect, it } from 'vitest';
import type { RepositoryEventInfo, WatchFailure } from '../api/events';
import { queryKeys } from '../api/queryKeys';
import { hasUnreportedChanges } from '../api/unreportedChanges';
import { FakeEventSource } from '../test/fakeEventSource';
import { useRepositoryEvents } from './useRepositoryEvents';

const failure: WatchFailure = {
  kind: 'WatchLimit',
  message: 'limit reached',
  setting: 'fs.inotify.max_user_watches',
  currentLimit: 8192,
  suggestedLimit: 524288,
  command: 'sudo sysctl -w fs.inotify.max_user_watches=524288',
  persistentCommand: 'echo fs.inotify.max_user_watches=524288 | sudo tee /etc/sysctl.d/60-burl-inotify.conf',
};

/** What an event carries. */
function info(change: Partial<RepositoryEventInfo> = {}): string {
  return JSON.stringify({ changedMsAgo: 0, reportsEveryChange: true, failure: null, ...change });
}

const failed = info({ reportsEveryChange: false, failure });

function setup(repoId = 'r1') {
  const client = new QueryClient();
  const keys: QueryKey[] = [queryKeys.status(repoId), ['repo', repoId, 'refs'], queryKeys.settings];
  const load = () => {
    for (const key of keys) {
      client.setQueryData(key, {});
    }
  };
  load();
  const wrapper = ({ children }: { children: ReactNode }) => (
    <QueryClientProvider client={client}>{children}</QueryClientProvider>
  );
  const hook = renderHook(({ id }) => useRepositoryEvents(id), { wrapper, initialProps: { id: repoId } });
  const stale = () => keys.filter((key) => client.getQueryState(key)?.isInvalidated === true);
  const source = () => {
    const [only] = FakeEventSource.open;
    if (only === undefined) {
      throw new Error('No open event source');
    }
    return only;
  };
  return { client, hook, load, stale, source };
}

describe('useRepositoryEvents', () => {
  afterEach(() => {
    for (const source of [...FakeEventSource.open]) {
      source.close();
    }
  });

  it('subscribes to the repository and closes the stream on unmount', () => {
    const { hook, source } = setup();

    expect(source().url).toBe('/api/repos/r1/events');
    hook.unmount();
    expect(FakeEventSource.open).toHaveLength(0);
  });

  it('invalidates the working-tree queries on a status change and everything on a HEAD change', () => {
    const { load, stale, source } = setup();

    act(() => {
      source().emit('ready', info());
      load();
      source().emit('status-changed', info());
    });
    expect(stale()).toEqual([queryKeys.status('r1')]);

    act(() => {
      source().emit('head-changed', info());
    });
    expect(stale()).toEqual([queryKeys.status('r1'), ['repo', 'r1', 'refs']]);
  });

  it('refreshes what was loaded before the stream was ready, also after a lost connection', () => {
    const { load, stale, source } = setup();
    act(() => {
      source().emit('ready', info());
    });
    expect(stale()).toEqual([queryKeys.status('r1'), ['repo', 'r1', 'refs']]);

    act(() => {
      load();
      source().fail();
      source().emit('ready', info());
    });

    expect(stale()).toEqual([queryKeys.status('r1'), ['repo', 'r1', 'refs']]);
  });

  it('reports a watch failure and then refreshes when the window regains focus', () => {
    const { hook, stale, source } = setup();

    act(() => {
      source().emit('watch-failed', failed);
    });
    expect(hook.result.current).toEqual(failure);
    expect(stale()).toEqual([]);

    act(() => {
      window.dispatchEvent(new Event('focus'));
    });
    expect(stale()).toEqual([queryKeys.status('r1'), ['repo', 'r1', 'refs']]);
  });

  it('refreshes everything, also the open repositories, when the repository was opened again', () => {
    const { client, hook, load, stale, source } = setup();
    act(() => {
      source().emit('ready', info());
      source().emit('watch-failed', failed);
      load();
      client.setQueryData(queryKeys.repositories, []);
    });

    act(() => {
      source().emit('repository-reopened', info());
    });

    expect(stale()).toEqual([queryKeys.status('r1'), ['repo', 'r1', 'refs']]);
    expect(client.getQueryState(queryKeys.repositories)?.isInvalidated).toBe(true);
    expect(hook.result.current).toBeNull();
  });

  it('knows whether changes can go unreported', () => {
    const { client, source } = setup();
    const unreported = () => hasUnreportedChanges(client, 'r1');

    source().emit('ready', info({ reportsEveryChange: false }));
    expect(unreported()).toBe(true);
    source().emit('repository-reopened', info());
    expect(unreported()).toBe(false);
    source().fail();
    expect(unreported()).toBe(true);
    source().emit('ready', info());
    expect(unreported()).toBe(false);
    act(() => {
      source().emit('watch-failed', failed);
    });
    expect(unreported()).toBe(true);
  });

  it('forgets a failure that is not reported again after a lost connection', () => {
    const { hook, source } = setup();
    act(() => {
      source().emit('ready', info({ reportsEveryChange: false }));
      source().emit('watch-failed', failed);
    });
    expect(hook.result.current).toEqual(failure);

    act(() => {
      source().fail();
      source().emit('ready', info());
    });

    expect(hook.result.current).toBeNull();
  });

  it('forgets the failure of the previous repository', () => {
    const { hook, source } = setup();
    act(() => {
      source().emit('watch-failed', failed);
    });

    hook.rerender({ id: 'r2' });

    expect(hook.result.current).toBeNull();
    expect(source().url).toBe('/api/repos/r2/events');
  });
});
