import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { createMemoryRouter, RouterProvider, useLocation } from 'react-router';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { queryKeys } from '../api/queryKeys';
import { KeyboardProvider } from '../keyboard/KeyboardProvider';
import { answerLater } from '../test/answerLater';
import { InlinePathSearch } from '../test/inlinePathSearch';
import { json, mockApi, problem } from '../test/mockApi';
import { PathSearchContext } from './pathSearch';
import { QuickOpen } from './QuickOpen';

const repoId = '00000000000000aa';
const paths = ['README.md', 'src/app/main.ts', 'src/ui/Button.tsx', 'tests/button.test.ts'];

function LocationProbe() {
  const current = useLocation();
  return <span data-testid="location">{current.pathname + current.search}</span>;
}

function renderQuickOpen({ start = `/repo/${repoId}/changes`, available = true } = {}) {
  const searches: InlinePathSearch[] = [];
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const router = createMemoryRouter(
    [
      {
        path: '/repo/:repoId/*',
        element: (
          <>
            <QuickOpen repoId={repoId} available={available} />
            <LocationProbe />
          </>
        ),
      },
    ],
    { initialEntries: [start] },
  );
  const view = render(
    <QueryClientProvider client={client}>
      <PathSearchContext
        value={() => {
          const search = new InlinePathSearch();
          searches.push(search);
          return search;
        }}
      >
        <KeyboardProvider overrides={{}}>
          <RouterProvider router={router} />
        </KeyboardProvider>
      </PathSearchContext>
    </QueryClientProvider>,
  );
  return { client, searches, view };
}

function pressCtrlP() {
  fireEvent.keyDown(window, { key: 'p', code: 'KeyP', ctrlKey: true });
}

async function options(): Promise<string[]> {
  const list = await screen.findByRole('listbox', { name: 'Files' });
  await waitFor(() => {
    expect(list.getAttribute('aria-busy')).toBe('false');
  });
  return within(list)
    .queryAllByRole('option')
    .map((option) => option.getAttribute('title') ?? '');
}

describe('QuickOpen', () => {
  afterEach(() => {
    cleanup();
    vi.unstubAllGlobals();
  });

  it('lists the tracked files and narrows them as the query is typed', async () => {
    mockApi({ [`GET /api/repos/${repoId}/files`]: () => json(paths) });
    renderQuickOpen();

    pressCtrlP();

    expect(await options()).toEqual(paths);
    fireEvent.change(screen.getByRole('combobox', { name: 'File name or path' }), {
      target: { value: 'button' },
    });
    await waitFor(async () => {
      expect(await options()).toEqual(['src/ui/Button.tsx', 'tests/button.test.ts']);
    });
  });

  it('opens the chosen file in the Files view at HEAD', async () => {
    mockApi({ [`GET /api/repos/${repoId}/files`]: () => json(paths) });
    renderQuickOpen();
    pressCtrlP();
    const input = await screen.findByRole('combobox', { name: 'File name or path' });

    fireEvent.change(input, { target: { value: 'main' } });
    await waitFor(async () => {
      expect(await options()).toEqual(['src/app/main.ts']);
    });
    fireEvent.keyDown(input, { key: 'Enter' });

    expect(screen.queryByRole('dialog')).toBeNull();
    expect(screen.getByTestId('location').textContent).toBe(`/repo/${repoId}/files?path=src%2Fapp%2Fmain.ts`);
  });

  it('opens the match of the whole text when Enter is pressed before it is found', async () => {
    const { released, release } = answerLater();
    mockApi({
      [`GET /api/repos/${repoId}/files`]: async () => {
        await released;
        return json(paths);
      },
    });
    renderQuickOpen();
    pressCtrlP();
    const input = await screen.findByRole('combobox', { name: 'File name or path' });
    fireEvent.change(input, { target: { value: 'main' } });
    fireEvent.keyDown(input, { key: 'Enter' });
    expect(screen.queryByRole('dialog')).not.toBeNull();

    release();

    await waitFor(() => {
      expect(screen.getByTestId('location').textContent).toBe(
        `/repo/${repoId}/files?path=src%2Fapp%2Fmain.ts`,
      );
    });
    expect(screen.queryByRole('dialog')).toBeNull();

    pressCtrlP();
    expect(await options()).toEqual(paths);
    const again = screen.getByRole('combobox', { name: 'File name or path' });
    fireEvent.change(again, { target: { value: 'button' } });
    fireEvent.keyDown(again, { key: 'Enter' });

    await waitFor(() => {
      expect(screen.getByTestId('location').textContent).toBe(
        `/repo/${repoId}/files?path=src%2Fui%2FButton.tsx`,
      );
    });
  });

  it('does not open a file when the text is changed after Enter', async () => {
    const { released, release } = answerLater();
    mockApi({
      [`GET /api/repos/${repoId}/files`]: async () => {
        await released;
        return json(paths);
      },
    });
    renderQuickOpen();
    pressCtrlP();
    const input = await screen.findByRole('combobox', { name: 'File name or path' });
    fireEvent.change(input, { target: { value: 'main' } });
    fireEvent.keyDown(input, { key: 'Enter' });
    fireEvent.change(input, { target: { value: 'button' } });

    release();

    expect(await options()).toEqual(['src/ui/Button.tsx', 'tests/button.test.ts']);
    expect(screen.queryByRole('dialog')).not.toBeNull();
  });

  it('keeps the revision of the Files view', async () => {
    mockApi({ [`GET /api/repos/${repoId}/files`]: () => json(paths) });
    renderQuickOpen({ start: `/repo/${repoId}/files?rev=v1.0&path=README.md&tab=history` });
    pressCtrlP();
    const input = await screen.findByRole('combobox', { name: 'File name or path' });

    fireEvent.change(input, { target: { value: 'btn' } });
    await waitFor(async () => {
      expect((await options())[0]).toBe('src/ui/Button.tsx');
    });
    fireEvent.keyDown(input, { key: 'ArrowDown' });
    fireEvent.keyDown(input, { key: 'Enter' });

    expect(screen.getByTestId('location').textContent).toBe(
      `/repo/${repoId}/files?rev=v1.0&path=tests%2Fbutton.test.ts`,
    );
  });

  it('lists the files once and again only after the index changed', async () => {
    let listed = paths;
    const calls = mockApi({ [`GET /api/repos/${repoId}/files`]: () => json(listed) });
    const { client, searches } = renderQuickOpen();
    pressCtrlP();
    await options();
    fireEvent.keyDown(screen.getByRole('combobox'), { key: 'Escape' });
    expect(screen.queryByRole('dialog')).toBeNull();

    pressCtrlP();
    await options();
    expect(calls.filter((call) => call.endsWith('/files'))).toHaveLength(1);

    listed = [...paths, 'src/added.ts'];
    await act(() => client.invalidateQueries({ queryKey: queryKeys.trackedFiles(repoId) }));
    fireEvent.change(screen.getByRole('combobox'), { target: { value: 'added' } });

    await waitFor(async () => {
      expect(await options()).toEqual(['src/added.ts']);
    });
    expect(calls.filter((call) => call.endsWith('/files'))).toHaveLength(2);
    expect(searches).toHaveLength(1);
    expect(searches[0]?.pathLists).toBe(2);
  });

  it('shows why the files cannot be listed', async () => {
    mockApi({ [`GET /api/repos/${repoId}/files`]: () => problem(500, 'git-failed', 'git ls-files failed.') });
    renderQuickOpen();

    pressCtrlP();

    expect(await screen.findByText('git ls-files failed.')).toBeTruthy();
  });

  it('is off in a bare repository and ends its search with the tab', async () => {
    mockApi({ [`GET /api/repos/${repoId}/files`]: () => json(paths) });
    const bare = renderQuickOpen({ available: false });
    pressCtrlP();
    expect(screen.queryByRole('dialog')).toBeNull();
    bare.view.unmount();

    const { searches, view } = renderQuickOpen();
    pressCtrlP();
    await options();
    view.unmount();

    expect(searches[0]?.disposed).toBe(true);
  });
});
