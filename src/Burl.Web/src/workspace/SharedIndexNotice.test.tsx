import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { queryKeys } from '../api/queryKeys';
import { RepositoryStatesProvider } from '../app/RepositoryStatesProvider';
import { EditBuffersProvider } from '../edit/EditBuffersProvider';
import { json, mockApi, problem, type Handler } from '../test/mockApi';
import { SharedIndexNotice } from './SharedIndexNotice';

const repoId = '00000000000000aa';
const path = `/api/repos/${repoId}/shared-index`;
const name = 'Repository shared with another system';

function renderNotice(handlers: Record<string, Handler>) {
  const calls = mockApi(handlers);
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <RepositoryStatesProvider>
        <EditBuffersProvider>
          <SharedIndexNotice repoId={repoId} />
        </EditBuffersProvider>
      </RepositoryStatesProvider>
    </QueryClientProvider>,
  );
  return calls;
}

describe('SharedIndexNotice', () => {
  afterEach(() => {
    cleanup();
    vi.unstubAllGlobals();
  });

  it('shows nothing when only one system uses the repository', async () => {
    const calls = renderNotice({ [`GET ${path}`]: () => json({ offersMinimalCheck: false }) });

    await waitFor(() => {
      expect(calls).toEqual([`GET ${path}`]);
    });
    expect(screen.queryByRole('region', { name })).toBeNull();
  });

  it('sets the check and goes away', async () => {
    let offered = true;
    renderNotice({
      [`GET ${path}`]: () => json({ offersMinimalCheck: offered }),
      [`POST ${path}/minimal-check`]: () => {
        offered = false;
        return new Response(null, { status: 204 });
      },
    });

    fireEvent.click(await screen.findByRole('button', { name: 'Set it' }));

    await waitFor(() => {
      expect(screen.queryByRole('region', { name })).toBeNull();
    });
    expect(offered).toBe(false);
  });

  it('shows why the check was not set and stays', async () => {
    renderNotice({
      [`GET ${path}`]: () => json({ offersMinimalCheck: true }),
      [`POST ${path}/minimal-check`]: () =>
        problem(409, 'repository-locked', 'could not lock config file .git/config: File exists'),
    });

    fireEvent.click(await screen.findByRole('button', { name: 'Set it' }));

    expect((await screen.findByRole('alert')).textContent).toContain('could not lock config file');
    expect(screen.getByRole('region', { name })).toBeDefined();
  });

  it('asks for trust when the repository defines programs', async () => {
    renderNotice({
      [`GET ${path}`]: () => json({ offersMinimalCheck: true }),
      [`POST ${path}/minimal-check`]: () => problem(409, 'writes-not-allowed', 'The repository has hooks.'),
    });

    fireEvent.click(await screen.findByRole('button', { name: 'Set it' }));

    expect(
      await screen.findByRole('alertdialog', { name: 'Trust this repository to change it?' }),
    ).toBeDefined();
  });

  it('is not offered again after it was declined', async () => {
    const calls = renderNotice({
      [`GET ${path}`]: () => json({ offersMinimalCheck: true }),
      [`POST ${path}/declined`]: () => new Response(null, { status: 204 }),
    });

    fireEvent.click(await screen.findByRole('button', { name: 'Not here' }));

    await waitFor(() => {
      expect(screen.queryByRole('region', { name })).toBeNull();
    });
    expect(calls).toEqual([`GET ${path}`, `POST ${path}/declined`]);
  });

  it('stays away when a read that began before it was declined ends', async () => {
    const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const reads: ((response: Response) => void)[] = [];
    mockApi({
      [`GET ${path}`]: () =>
        client.getQueryData(queryKeys.sharedIndex(repoId)) === undefined
          ? json({ offersMinimalCheck: true })
          : new Promise((resolve) => reads.push(resolve)),
      [`POST ${path}/declined`]: () => new Response(null, { status: 204 }),
    });
    render(
      <QueryClientProvider client={client}>
        <RepositoryStatesProvider>
          <EditBuffersProvider>
            <SharedIndexNotice repoId={repoId} />
          </EditBuffersProvider>
        </RepositoryStatesProvider>
      </QueryClientProvider>,
    );
    const decline = await screen.findByRole('button', { name: 'Not here' });
    void client.invalidateQueries({ queryKey: queryKeys.sharedIndex(repoId) });
    await waitFor(() => {
      expect(reads).toHaveLength(1);
    });

    fireEvent.click(decline);
    await waitFor(() => {
      expect(screen.queryByRole('region', { name })).toBeNull();
    });
    reads[0]?.(json({ offersMinimalCheck: true }));
    await new Promise((resolve) => setTimeout(resolve, 20));

    expect(screen.queryByRole('region', { name })).toBeNull();
  });
});
