import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { App } from './App';
import { appEventsUrl } from './api/appInfo';
import type { RepositoryInfo } from './api/repositories';
import { FakeEventSource } from './test/fakeEventSource';
import { json, mockApi, problem, type Handler } from './test/mockApi';
import { defaultPreferences } from './test/preferences';

const repository: RepositoryInfo = {
  id: '00000000000000aa',
  workingTree: '/home/alice/projects/example',
  gitDirectory: '/home/alice/projects/example/.git',
  location: '/home/alice/projects/example',
  remote: null,
  isBare: false,
  isPartialClone: false,
  keepsReflog: true,
  trust: {
    isTrusted: false,
    isRestricted: false,
    commandSettings: [],
    allowsWrites: true,
    writeCommandSettings: [],
  },
};

const settings = {
  preferences: defaultPreferences,
  recentRepositories: [{ path: '/home/alice/projects/example', name: 'example', exists: true }],
  keyboardShortcuts: { overrides: {} },
};

function baseHandlers(overrides: Record<string, Handler> = {}): Record<string, Handler> {
  let open: RepositoryInfo[] = [];
  return {
    'GET /api/app/info': () => json({ version: '1.2.3', canPickFolder: false, isOnWayland: false }),
    'POST /api/app/ready': () => new Response(null, { status: 204 }),
    'PUT /api/app/unsaved-changes': () => new Response(null, { status: 204 }),
    'GET /api/app/damaged-files': () => json([]),
    'GET /api/app/update': () =>
      json({
        supported: false,
        currentVersion: null,
        availableVersion: null,
        phase: 'Idle',
        downloadProgress: null,
        error: null,
      }),
    'POST /api/app/launch-requests/take': () => json([]),
    'POST /api/app-state/previous-tabs/restore-at-startup': () =>
      json({ tabs: [], activeRepoId: null, skipped: [], groups: [], waiting: 0 }),
    'GET /api/app-state/previous-tabs': () => json({ tabs: [] }),
    'GET /api/app-state/tabs': () => json({ tabs: [], groups: [] }),
    'PUT /api/app-state/tabs': () => new Response(null, { status: 204 }),
    'GET /api/settings': () => json(settings),
    'GET /api/repos': () => json(open),
    'POST /api/repos/open': async (request) => {
      const body = (await request.json()) as { path: string };
      if (!body.path.startsWith('/home/alice/projects/example')) {
        return problem(404, 'not-a-repository', `'${body.path}' is not inside a git repository.`);
      }
      open = [repository];
      return json(repository);
    },
    'GET /api/repos/00000000000000aa/status': () =>
      json({
        branch: { commit: 'c4653c6aa', head: 'main', upstream: 'origin/main', ahead: 2, behind: 0 },
        operation: null,
        changes: { staged: 1, unstaged: 1, untracked: 1, conflicted: 0 },
        entries: [
          { kind: 'Changed', path: 'src/app.ts', index: 'Modified', worktree: 'Unmodified' },
          { kind: 'Changed', path: 'README.md', index: 'Unmodified', worktree: 'Modified' },
          { kind: 'Untracked', path: 'notes.txt' },
        ],
      }),
    'GET /api/repos/00000000000000aa/shared-index': () => json({ offersMinimalCheck: false }),
    ...overrides,
  };
}

function renderApp() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <App />
    </QueryClientProvider>,
  );
}

describe('App', () => {
  beforeEach(() => {
    window.history.replaceState(null, '', '/');
    localStorage.clear();
  });

  afterEach(() => {
    cleanup();
    vi.unstubAllGlobals();
  });

  it('shows the start page with recent repositories and reports ready to the host', async () => {
    const calls = mockApi(baseHandlers());

    renderApp();

    expect(await screen.findByRole('heading', { name: 'Open a repository' })).toBeDefined();
    expect(await screen.findByText('/home/alice/projects/example')).toBeDefined();
    expect(screen.queryByRole('button', { name: /Open folder/ })).toBeNull();
    await vi.waitFor(() => {
      expect(calls).toContain('POST /api/app/ready');
    });
  });

  it('drops an implicit launch request outside a repository without an error', async () => {
    const calls = mockApi(
      baseHandlers({
        'POST /api/app/launch-requests/take': () => json([{ path: '/home/alice', isExplicit: false }]),
      }),
    );

    renderApp();

    await vi.waitFor(() => {
      expect(calls).toContain('POST /api/repos/open');
    });
    expect(screen.queryByRole('alert')).toBeNull();
    expect(screen.getByRole('heading', { name: 'Open a repository' })).toBeDefined();
  });

  it('opens the repository of an explicit launch request in a tab with its changes', async () => {
    const calls = mockApi(
      baseHandlers({
        'POST /api/app/launch-requests/take': () =>
          json([{ path: '/home/alice/projects/example/src', isExplicit: true }]),
      }),
    );

    renderApp();

    const tabs = await screen.findByRole('navigation', { name: 'Repositories' });
    expect(await within(tabs).findByRole('link', { name: 'example' })).toBeDefined();
    expect(await screen.findByRole('heading', { name: 'main' })).toBeDefined();
    expect(screen.getByRole('button', { name: 'Push 2' })).toBeDefined();
    expect(screen.getByRole('button', { name: 'Pull' })).toBeDefined();
    expect(screen.getByText('· 3 changes')).toBeDefined();
    const list = await screen.findByRole('listbox', { name: 'Changed files' });
    expect(within(list).getByText('Staged')).toBeDefined();
    expect(within(list).getByText('app.ts')).toBeDefined();
    expect(within(list).getByText('Untracked')).toBeDefined();
    expect(window.location.pathname).toBe('/repo/00000000000000aa/changes');
    expect(calls.filter((call) => call === 'GET /api/repos/00000000000000aa/status')).toHaveLength(1);
  });

  it('says why a bare repository has no changes', async () => {
    const bare: RepositoryInfo = {
      ...repository,
      workingTree: null,
      gitDirectory: '/home/alice/projects/example.git',
      location: '/home/alice/projects/example.git',
      isBare: true,
    };
    mockApi(
      baseHandlers({
        'GET /api/repos': () => json([bare]),
        'GET /api/repos/00000000000000aa/status': () =>
          json({
            branch: { commit: 'c4653c6aa', head: 'main', upstream: null, ahead: null, behind: null },
            operation: null,
            changes: { staged: 0, unstaged: 0, untracked: 0, conflicted: 0 },
            entries: [],
          }),
      }),
    );
    window.history.replaceState(null, '', '/repo/00000000000000aa/changes');

    renderApp();

    expect(await screen.findByText('A bare repository has no working tree.')).toBeDefined();
    expect(screen.queryByRole('textbox', { name: 'Commit message' })).toBeNull();
  });

  it('shows the working tree against the revision and paths of a burl diff launch', async () => {
    const bodies: unknown[] = [];
    mockApi(
      baseHandlers({
        'POST /api/app/launch-requests/take': () =>
          json([
            {
              path: '/home/alice/projects/example',
              isExplicit: true,
              target: { staged: false, revision: 'c4653c6aa0', revisionLabel: 'HEAD~1', paths: ['src'] },
            },
          ]),
        'POST /api/repos/00000000000000aa/diff/files': async (request) => {
          bodies.push(await request.json());
          return json([{ type: 'Modified', path: 'src/app.ts' }]);
        },
      }),
    );

    renderApp();

    const list = await screen.findByRole('listbox', { name: 'Changed files' });
    expect(within(list).getByText('Since HEAD~1')).toBeDefined();
    expect(within(list).getByText('app.ts')).toBeDefined();
    expect(screen.getByRole('status').textContent).toContain(
      'Working tree vs HEAD~1 (c4653c6) · Limited to src',
    );
    expect(window.location.search).toBe('?rev=c4653c6aa0&label=HEAD%7E1&path=src');
    expect(bodies).toEqual([{ from: 'c4653c6aa0', to: 'worktree', paths: ['src'] }]);

    fireEvent.click(screen.getByRole('link', { name: 'Show all changes' }));

    expect(await within(list).findByText('Staged')).toBeDefined();
    expect(within(list).getByText('notes.txt')).toBeDefined();
    expect(screen.queryByRole('status')).toBeNull();
  });

  it('opens the repository of a launch forwarded to the running instance', async () => {
    const pending = [[], [{ path: '/home/alice/projects/example', isExplicit: true }]];
    mockApi(
      baseHandlers({
        'POST /api/app/launch-requests/take': () => json(pending.shift() ?? []),
      }),
    );

    renderApp();

    expect(await screen.findByRole('heading', { name: 'Open a repository' })).toBeDefined();
    const appEvents = await vi.waitFor(() => {
      const source = FakeEventSource.open.find((candidate) => candidate.url === appEventsUrl);
      if (source === undefined) {
        throw new Error('The app events stream is not open.');
      }
      return source;
    });
    appEvents.emit('launch-requested');

    const tabs = await screen.findByRole('navigation', { name: 'Repositories' });
    expect(await within(tabs).findByRole('link', { name: 'example' })).toBeDefined();
    await vi.waitFor(() => {
      expect(window.location.pathname).toBe('/repo/00000000000000aa/changes');
    });
  });

  it('opens a repository on a server read-only', async () => {
    const remote: RepositoryInfo = {
      ...repository,
      workingTree: '/srv/example',
      gitDirectory: '/srv/example/.git',
      location: 'ssh://alice@server.test/srv/example',
      remote: 'alice@server.test',
      trust: { ...repository.trust, allowsWrites: false },
    };
    let open: RepositoryInfo[] = [];
    mockApi(
      baseHandlers({
        'GET /api/repos': () => json(open),
        'POST /api/repos/open': () => {
          open = [remote];
          return json(remote);
        },
      }),
    );
    renderApp();

    fireEvent.change(await screen.findByLabelText('Repository path'), {
      target: { value: 'alice@server.test:/srv/example' },
    });
    fireEvent.click(screen.getByRole('button', { name: 'Open' }));

    const tabs = await screen.findByRole('navigation', { name: 'Repositories' });
    expect(await within(tabs).findByRole('link', { name: 'example on server.test' })).toBeDefined();
    expect(await screen.findByText('on alice@server.test · read-only')).toBeDefined();
    const list = await screen.findByRole('listbox', { name: 'Changed files' });
    expect(await within(list).findByText('app.ts')).toBeDefined();
    expect(screen.queryByRole('button', { name: 'Fetch' })).toBeNull();
    expect(screen.queryByRole('textbox', { name: 'Commit message' })).toBeNull();
    expect(within(list).queryByRole('button', { name: /Stage/ })).toBeNull();
  });

  it('saves a recent repository and offers its server for another location', async () => {
    let current = {
      ...settings,
      recentRepositories: [
        { path: 'ssh://alice@server.test/srv/app', name: 'app on server.test', exists: true },
      ],
      savedRepositories: [] as { path: string; name: string; exists: boolean }[],
    };
    const calls = mockApi(
      baseHandlers({
        'GET /api/settings': () => json(current),
        'PUT /api/settings/saved': async (request) => {
          const { location } = (await request.json()) as { location: string };
          current = {
            ...current,
            savedRepositories: [{ path: location, name: 'app on server.test', exists: true }],
          };
          return json(current);
        },
      }),
    );
    renderApp();

    fireEvent.click(await screen.findByRole('button', { name: 'Save app on server.test' }));

    const saved = await screen.findByRole('region', { name: 'Saved' });
    expect(within(saved).getByText('ssh://alice@server.test/srv/app')).toBeDefined();
    expect(calls).toContain('PUT /api/settings/saved');
    expect(screen.queryByRole('button', { name: 'Save app on server.test' })).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'alice@server.test' }));
    expect(screen.getByLabelText<HTMLInputElement>('Repository path').value).toBe('ssh://alice@server.test/');
  });

  it('shows why a typed path cannot be opened', async () => {
    mockApi(baseHandlers());
    renderApp();

    fireEvent.change(await screen.findByLabelText('Repository path'), {
      target: { value: '/tmp/elsewhere' },
    });
    fireEvent.click(screen.getByRole('button', { name: 'Open' }));

    expect((await screen.findByRole('alert')).textContent).toContain(
      "'/tmp/elsewhere' is not inside a git repository.",
    );
  });

  it('selects changes with the keyboard and keeps the selection in the URL', async () => {
    mockApi(
      baseHandlers({
        'POST /api/app/launch-requests/take': () =>
          json([{ path: '/home/alice/projects/example', isExplicit: true }]),
      }),
    );
    renderApp();

    const list = await screen.findByRole('listbox', { name: 'Changed files' });
    await within(list).findByText('app.ts');
    fireEvent.keyDown(list, { key: 'ArrowDown' });
    fireEvent.keyDown(list, { key: 'ArrowDown' });

    expect(within(list).getByRole('option', { selected: true }).textContent).toContain('README.md');
    await vi.waitFor(() => {
      expect(new URLSearchParams(window.location.search).get('change')).toBe('unstaged:README.md');
    });
  });

  it('saves the next theme when the theme button is clicked', async () => {
    const saved: unknown[] = [];
    mockApi(
      baseHandlers({
        'PUT /api/settings/preferences': async (request) => {
          saved.push(await request.json());
          return json({ theme: 'Light' });
        },
      }),
    );
    renderApp();

    const button = await screen.findByRole<HTMLButtonElement>('button', { name: 'Theme: follow the system' });
    await vi.waitFor(() => {
      expect(button.disabled).toBe(false);
    });
    fireEvent.click(button);

    await vi.waitFor(() => {
      expect(saved).toEqual([{ ...defaultPreferences, theme: 'Light' }]);
    });
  });

  it('shows an error when the host is unreachable', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn(() => Promise.resolve(new Response(null, { status: 401 }))),
    );

    renderApp();

    expect((await screen.findByRole('alert')).textContent).toContain('HTTP 401');
  });
});
