import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { createMemoryRouter, RouterProvider, useLocation } from 'react-router';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { removeClipboard, stubClipboard } from '../test/clipboard';
import type { FileRevision, TreeEntry, TreeListing } from '../api/files';
import { RepositoryStates } from '../app/repositoryStates';
import { RepositoryStatesProvider } from '../app/RepositoryStatesProvider';
import { json, mockApi, problem, type Handler } from '../test/mockApi';
import { defaultPreferences } from '../test/preferences';
import { FilesView } from './FilesView';

const repoId = '00000000000000aa';
const head = 'a'.repeat(40);

function entry(path: string, kind: TreeEntry['kind'] = 'File'): TreeEntry {
  return {
    name: path.split('/').pop() ?? path,
    path,
    kind,
    objectId: '0'.repeat(40),
    size: kind === 'Directory' ? null : 10,
  };
}

const listings: Record<string, TreeListing> = {
  '': { commit: head, path: '', entries: [entry('src', 'Directory'), entry('README.md')] },
  src: { commit: head, path: 'src', entries: [entry('src/lib', 'Directory'), entry('src/main.ts')] },
  'src/lib': { commit: head, path: 'src/lib', entries: [entry('src/lib/util.ts')] },
};

const renamed: FileRevision = {
  commit: {
    id: 'b'.repeat(40),
    parents: ['c'.repeat(40)],
    authorName: 'Alice Example',
    authorEmail: 'alice@example.com',
    authorDate: '2026-01-05T09:00:00Z',
    subject: 'Rename the readme',
  },
  change: 'Renamed',
  path: 'README.md',
  previousPath: 'readme.txt',
};

function handlers(overrides: Record<string, Handler> = {}): Record<string, Handler> {
  return {
    'GET /api/settings': () => json({ preferences: defaultPreferences, recentRepositories: [] }),
    [`GET /api/repos/${repoId}/refs`]: () => json({ refs: [], unreadable: [] }),
    [`GET /api/repos/${repoId}/tree`]: (_, url) => {
      const listing = listings[url.searchParams.get('path') ?? ''];
      return listing === undefined ? problem(404, 'path-not-found', 'missing') : json(listing);
    },
    [`GET /api/repos/${repoId}/file`]: () => json({ kind: 'Binary', size: 2048, hasByteOrderMark: false }),
    [`GET /api/repos/${repoId}/file-history`]: () => json([renamed]),
    'GET /api/repos': () =>
      json([
        {
          id: repoId,
          workingTree: '/work/app',
          gitDirectory: '/work/app/.git',
          location: '/work/app',
          remote: null,
          isBare: false,
          isPartialClone: false,
          keepsReflog: true,
          trust: { isTrusted: true, isRestricted: false, commandSettings: [] },
        },
      ]),
    ...overrides,
  };
}

function LocationProbe() {
  const current = useLocation();
  return <span data-testid="location">{current.search}</span>;
}

function search(): URLSearchParams {
  return new URLSearchParams(screen.getByTestId('location').textContent);
}

function renderFiles(query = '', states = new RepositoryStates()) {
  const router = createMemoryRouter(
    [
      {
        path: '/repo/:repoId/files',
        element: (
          <>
            <FilesView />
            <LocationProbe />
          </>
        ),
      },
    ],
    { initialEntries: [`/repo/${repoId}/files${query}`] },
  );
  return render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <RepositoryStatesProvider store={states}>
        <RouterProvider router={router} />
      </RepositoryStatesProvider>
    </QueryClientProvider>,
  );
}

function treeItems(): string[] {
  return within(screen.getByRole('tree', { name: 'Files' }))
    .getAllByRole('treeitem')
    .map((item) => item.title);
}

describe('FilesView', () => {
  afterEach(() => {
    cleanup();
    vi.unstubAllGlobals();
    removeClipboard();
  });

  it('loads a directory when it is expanded', async () => {
    const calls = mockApi(handlers());
    renderFiles();

    await waitFor(() => {
      expect(treeItems()).toEqual(['src', 'README.md']);
    });
    expect(calls.filter((call) => call.includes('/tree'))).toEqual([`GET /api/repos/${repoId}/tree`]);

    fireEvent.click(screen.getByRole('treeitem', { name: /src/ }));

    await waitFor(() => {
      expect(treeItems()).toEqual(['src', 'src/lib', 'src/main.ts', 'README.md']);
    });
    expect(calls).toContain(`GET /api/repos/${repoId}/tree?path=src`);
  });

  it('keeps the directories expanded when the view is left and opened again', async () => {
    mockApi(handlers());
    const states = new RepositoryStates();
    const { unmount } = renderFiles('', states);
    fireEvent.click(await screen.findByRole('treeitem', { name: /src/ }));
    await screen.findByRole('treeitem', { name: /main\.ts/ });

    unmount();
    renderFiles('', states);

    await waitFor(() => {
      expect(treeItems()).toEqual(['src', 'src/lib', 'src/main.ts', 'README.md']);
    });
  });

  it('opens a file from the URL with its directories expanded', async () => {
    mockApi(handlers());
    renderFiles('?path=src%2Flib%2Futil.ts');

    await waitFor(() => {
      expect(treeItems()).toEqual(['src', 'src/lib', 'src/lib/util.ts', 'src/main.ts', 'README.md']);
    });
    expect(screen.getByRole('treeitem', { name: /util\.ts/ }).getAttribute('aria-selected')).toBe('true');
    expect(await screen.findByText('Binary file, 2.0 KB')).toBeTruthy();
  });

  it('moves through the tree with the keyboard', async () => {
    mockApi(handlers());
    renderFiles();
    const tree = await screen.findByRole('tree', { name: 'Files' });
    await waitFor(() => {
      expect(treeItems()).toHaveLength(2);
    });

    fireEvent.keyDown(tree, { key: 'ArrowDown' });
    fireEvent.keyDown(tree, { key: 'ArrowRight' });
    await waitFor(() => {
      expect(treeItems()).toContain('src/main.ts');
    });
    fireEvent.keyDown(tree, { key: 'ArrowRight' });
    fireEvent.keyDown(tree, { key: 'ArrowDown' });

    await waitFor(() => {
      expect(search().get('path')).toBe('src/main.ts');
    });

    fireEvent.keyDown(tree, { key: 'ArrowLeft' });
    fireEvent.keyDown(tree, { key: 'ArrowLeft' });

    await waitFor(() => {
      expect(treeItems()).toEqual(['src', 'README.md']);
    });
    expect(screen.getByRole('treeitem', { name: /src/ }).getAttribute('aria-selected')).toBe('true');
  });

  it('lists the commits of the file in the history tab', async () => {
    const calls = mockApi(handlers());
    renderFiles('?path=README.md');

    fireEvent.click(await screen.findByRole('tab', { name: 'History' }));

    const commits = await screen.findByRole('listbox', { name: 'Commits' });
    expect(within(commits).getByText('Rename the readme')).toBeTruthy();
    expect(search().get('tab')).toBe('history');
    expect(calls).toContain(
      `GET /api/repos/${repoId}/file-history?rev=${head}&path=README.md&skip=0&take=100`,
    );
  });

  it('shows the commits of the file that git has found while it searches for the rest', async () => {
    const older: FileRevision = {
      commit: { ...renamed.commit, id: 'c'.repeat(40), parents: [], subject: 'Add the readme' },
      change: 'Added',
      path: 'readme.txt',
      previousPath: null,
    };
    let git: ReadableStreamDefaultController<Uint8Array> | undefined;
    const output = new ReadableStream<Uint8Array>({
      start: (controller) => {
        git = controller;
      },
    });
    const send = (text: string) => git?.enqueue(new TextEncoder().encode(text));
    mockApi(handlers({ [`GET /api/repos/${repoId}/file-history`]: () => new Response(output) }));
    renderFiles('?path=README.md&tab=history');

    const commits = await screen.findByRole('listbox', { name: 'Commits' });
    send(`[${JSON.stringify(renamed)}`);
    expect(await within(commits).findByText('Rename the readme')).toBeTruthy();
    expect(within(commits).getByText('Loading more commits…')).toBeTruthy();

    send(`,${JSON.stringify(older)}]`);
    git?.close();
    expect(await within(commits).findByText('Add the readme')).toBeTruthy();
    await waitFor(() => {
      expect(within(commits).queryByText('Loading more commits…')).toBeNull();
    });
    expect(within(commits).getAllByRole('option')).toHaveLength(2);
  });

  it('keeps the shown commits while a page that failed halfway is read again', async () => {
    const revision = (index: number): FileRevision => ({
      ...renamed,
      commit: { ...renamed.commit, id: String(index).padStart(40, '0'), subject: `Change ${String(index)}` },
    });
    const firstPage = Array.from({ length: 100 }, (_, index) => revision(index));
    const answers: ReadableStreamDefaultController<Uint8Array>[] = [];
    const secondPage = () =>
      new Response(
        new ReadableStream<Uint8Array>({
          start: (controller) => {
            answers.push(controller);
          },
        }),
      );
    const send = (index: number, text: string) => answers[index]?.enqueue(new TextEncoder().encode(text));
    mockApi(
      handlers({
        [`GET /api/repos/${repoId}/file-history`]: (_, url) =>
          url.searchParams.get('skip') === '0' ? json(firstPage) : secondPage(),
      }),
    );
    renderFiles('?path=README.md&tab=history');
    const list = await screen.findByRole('listbox', { name: 'Commits' });
    await within(list).findByText('Change 0');
    list.scrollTop = 2400;
    fireEvent.scroll(list);
    await waitFor(() => {
      expect(answers).toHaveLength(1);
    });
    send(0, `[${JSON.stringify(revision(100))},${JSON.stringify(revision(101))}`);
    await within(list).findByText('Change 101');
    answers[0]?.error(new TypeError('The connection was lost.'));
    fireEvent.click(await within(list).findByRole('button', { name: 'Retry' }));
    await waitFor(() => {
      expect(answers).toHaveLength(2);
    });

    const shown: boolean[] = [];
    const observer = new MutationObserver(() => shown.push(within(list).queryByText('Change 101') !== null));
    observer.observe(list, { childList: true, subtree: true });
    send(1, `[${JSON.stringify(revision(100))}`);
    await new Promise((resolve) => setTimeout(resolve, 50));
    send(1, `,${JSON.stringify(revision(101))},${JSON.stringify(revision(102))}]`);
    answers[1]?.close();
    await within(list).findByText('Change 102');
    observer.disconnect();
    expect(shown).not.toContain(false);
  });

  it('copies the selected path and opens the folder of an entry from its context menu', async () => {
    const { writeText } = stubClipboard();
    const calls = mockApi(
      handlers({ [`POST /api/repos/${repoId}/open-folder`]: () => new Response(null, { status: 204 }) }),
    );
    renderFiles('?path=README.md');
    const tree = await screen.findByRole('tree', { name: 'Files' });
    await waitFor(() => {
      expect(treeItems()).toContain('README.md');
    });

    fireEvent.keyDown(tree, { key: 'c', code: 'KeyC', ctrlKey: true });
    await waitFor(() => {
      expect(writeText).toHaveBeenCalledWith('README.md');
    });

    fireEvent.contextMenu(screen.getByRole('treeitem', { name: /src/ }));
    const menu = screen.getByRole('menu', { name: 'src' });
    expect(
      within(menu).getByRole('menuitem', { name: 'Open in external editor' }).getAttribute('aria-disabled'),
    ).toBe('true');
    fireEvent.click(within(menu).getByRole('menuitem', { name: 'Open containing folder' }));

    await waitFor(() => {
      expect(calls).toContain(`POST /api/repos/${repoId}/open-folder`);
    });
  });
});
