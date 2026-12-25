import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { RepositoryStatus } from '../api/repositories';
import { RepositoryAccessProvider } from '../app/RepositoryAccessProvider';
import { RepositoryStatesProvider } from '../app/RepositoryStatesProvider';
import { EditBuffersProvider } from '../edit/EditBuffersProvider';
import { json, mockApi, problem } from '../test/mockApi';
import { LeftStashNotice } from './LeftStashNotice';

const repoId = '00000000000000aa';
const stash = 'd4d4d4d4d4d4d4d4d4d4d4d4d4d4d4d4d4d4d4d4';

function status(leftStash: string | null): RepositoryStatus {
  return {
    branch: {
      commit: 'a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1',
      head: 'main',
      upstream: null,
      ahead: null,
      behind: null,
      isUpstreamGone: false,
    },
    operation: null,
    leftStash,
    changes: { staged: 0, unstaged: 0, untracked: 0, conflicted: 0 },
    entries: [],
  };
}

function renderNotice(remote: string | null = null) {
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <RepositoryStatesProvider>
        <EditBuffersProvider>
          <RepositoryAccessProvider remote={remote}>
            <LeftStashNotice repoId={repoId} />
          </RepositoryAccessProvider>
        </EditBuffersProvider>
      </RepositoryStatesProvider>
    </QueryClientProvider>,
  );
}

describe('LeftStashNotice', () => {
  afterEach(() => {
    cleanup();
    vi.unstubAllGlobals();
  });

  it('adds the changes to the stashes and disappears', async () => {
    const bodies: unknown[] = [];
    let left: string | null = stash;
    mockApi({
      [`GET /api/repos/${repoId}/status`]: () => json(status(left)),
      [`POST /api/repos/${repoId}/stashes/keep`]: async (request: Request) => {
        bodies.push(await request.json());
        left = null;
        return new Response(null, { status: 204 });
      },
    });
    renderNotice();

    fireEvent.click(await screen.findByRole('button', { name: 'Add to Stashes' }));

    await waitFor(() => {
      expect(screen.queryByRole('region', { name: 'Changes put aside' })).toBeNull();
    });
    expect(bodies).toEqual([{ commit: stash }]);
  });

  it('stays when the changes could not be added', async () => {
    mockApi({
      [`GET /api/repos/${repoId}/status`]: () => json(status(stash)),
      [`POST /api/repos/${repoId}/stashes/keep`]: () => problem(422, 'git-refused', 'The disk is full.'),
    });
    renderNotice();

    fireEvent.click(await screen.findByRole('button', { name: 'Add to Stashes' }));

    expect(await screen.findByText(/The disk is full/)).toBeDefined();
    expect(screen.getByRole('region', { name: 'Changes put aside' })).toBeDefined();
  });

  it('offers nothing for a repository on a server', async () => {
    mockApi({ [`GET /api/repos/${repoId}/status`]: () => json(status(stash)) });
    renderNotice('alice@server');

    await screen.findByRole('region', { name: 'Changes put aside' });
    expect(screen.queryByRole('button')).toBeNull();
  });
});
