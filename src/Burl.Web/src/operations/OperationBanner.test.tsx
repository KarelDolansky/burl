import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { OperationDetails } from '../api/operations';
import type { RepositoryStatus } from '../api/repositories';
import { RepositoryStatesProvider } from '../app/RepositoryStatesProvider';
import { EditBuffersProvider } from '../edit/EditBuffersProvider';
import { json, mockApi, problem } from '../test/mockApi';
import { OperationBanner } from './OperationBanner';

const repoId = '00000000000000aa';
const headId = 'a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1';
const ontoId = 'b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2';

function status(operation: RepositoryStatus['operation'], conflicted: number): RepositoryStatus {
  return {
    branch: {
      commit: headId,
      head: operation === 'Rebase' ? null : 'main',
      upstream: null,
      ahead: null,
      behind: null,
      isUpstreamGone: false,
    },
    operation,
    leftStash: null,
    changes: { staged: 0, unstaged: 0, untracked: 0, conflicted },
    entries: [],
  };
}

const rebase: OperationDetails = {
  operation: 'Rebase',
  incoming: null,
  message: null,
  branch: 'feature',
  onto: ontoId,
  step: 2,
  total: 3,
  stoppedAt: 'c3c3c3c3c3c3c3c3c3c3c3c3c3c3c3c3c3c3c3c3',
  remaining: null,
  headWhenStopped: null,
};

function renderBanner(client = new QueryClient({ defaultOptions: { queries: { retry: false } } })) {
  return render(
    <QueryClientProvider client={client}>
      <MemoryRouter>
        <RepositoryStatesProvider>
          <EditBuffersProvider>
            <OperationBanner repoId={repoId} />
          </EditBuffersProvider>
        </RepositoryStatesProvider>
      </MemoryRouter>
    </QueryClientProvider>,
  );
}

/** The buttons wait for the state of the operation. */
async function clickOnceEnabled(name: string) {
  const button = await screen.findByRole('button', { name });
  await waitFor(() => {
    expect(button.hasAttribute('disabled')).toBe(false);
  });
  fireEvent.click(button);
}

describe('OperationBanner', () => {
  afterEach(() => {
    cleanup();
    vi.unstubAllGlobals();
  });

  it('shows nothing without a merge or rebase', async () => {
    const calls = mockApi({ [`GET /api/repos/${repoId}/status`]: () => json(status(null, 0)) });
    renderBanner();

    await waitFor(() => {
      expect(calls).toContain(`GET /api/repos/${repoId}/status`);
    });
    expect(screen.queryByRole('status')).toBeNull();
  });

  it('names conflicts that no operation in progress explains', async () => {
    mockApi({ [`GET /api/repos/${repoId}/status`]: () => json(status(null, 2)) });
    renderBanner();

    const notice = await screen.findByRole('status', { name: 'Conflicts' });
    expect(notice.textContent).toContain('2 files have conflicts.');
    expect(screen.getByRole('link', { name: 'Changes' }).getAttribute('href')).toBe(
      `/repo/${repoId}/changes`,
    );
  });

  it('shows the rebase step and continues once no conflicts are left', async () => {
    let conflicted = 1;
    const calls = mockApi({
      [`GET /api/repos/${repoId}/status`]: () => json(status('Rebase', conflicted)),
      [`GET /api/repos/${repoId}/operation`]: () => json(rebase),
      [`POST /api/repos/${repoId}/operation/continue`]: () => json({ stoppedIn: null }),
    });
    const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    renderBanner(client);

    const banner = await screen.findByRole('status', { name: 'Operation in progress' });
    await waitFor(() => {
      expect(banner.textContent).toContain('Rebasing feature onto b2b2b2b – commit 2 of 3.');
    });
    expect(banner.textContent).toContain('1 file has conflicts');
    expect(screen.getByRole('button', { name: 'Continue' }).hasAttribute('disabled')).toBe(true);

    conflicted = 0;
    await client.invalidateQueries();
    const enabled = screen.getByRole('button', { name: 'Continue' });
    await waitFor(() => {
      expect(enabled.hasAttribute('disabled')).toBe(false);
    });
    fireEvent.click(enabled);

    await waitFor(() => {
      expect(calls).toContain(`POST /api/repos/${repoId}/operation/continue`);
    });
  });

  it('asks before it leaves out a commit, and leaves out only the one it named', async () => {
    const bodies: unknown[] = [];
    let stoppedAt = rebase.stoppedAt;
    mockApi({
      [`GET /api/repos/${repoId}/status`]: () => json(status('Rebase', 1)),
      [`GET /api/repos/${repoId}/operation`]: () => json({ ...rebase, stoppedAt }),
      [`POST /api/repos/${repoId}/operation/skip`]: async (request) => {
        bodies.push(await request.json());
        return json({ stoppedIn: 'Rebase' });
      },
    });
    const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    renderBanner(client);
    await screen.findByText('Stopped at c3c3c3c.');

    fireEvent.click(screen.getByRole('button', { name: 'Skip commit' }));
    const dialog = screen.getByRole('alertdialog', { name: 'Leave out commit c3c3c3c?' });
    expect(dialog.textContent).toContain('Conflicts resolved so far are taken back. Burl keeps a copy');
    fireEvent.click(within(dialog).getByRole('button', { name: 'Cancel' }));
    expect(screen.queryByRole('alertdialog')).toBeNull();
    expect(bodies).toEqual([]);

    fireEvent.click(screen.getByRole('button', { name: 'Skip commit' }));
    stoppedAt = ontoId;
    await client.invalidateQueries();
    await screen.findByText('Stopped at b2b2b2b.');
    fireEvent.click(within(screen.getByRole('alertdialog')).getByRole('button', { name: 'Skip commit' }));

    await waitFor(() => {
      expect(bodies).toEqual([{ operation: 'Rebase', stoppedAt: rebase.stoppedAt, withoutBackup: false }]);
    });
  });

  it.each([
    ['Rebase', 'Skip commit', /changes of one\.txt, two\.txt\. Burl keeps a copy/],
    ['Rebase', 'Abort rebase', /changes of one\.txt, two\.txt\. Burl keeps a copy/],
    ['CherryPick', 'Abort cherry-pick', /Conflicts resolved so far are taken back\. Burl/],
  ] as const)('names the other files whose changes a %s takes away (%s)', async (kind, button, text) => {
    mockApi({
      [`GET /api/repos/${repoId}/status`]: () =>
        json({
          ...status(kind, 1),
          entries: [
            { kind: 'Unmerged', path: 'conflict.txt', index: 'Unmerged', worktree: 'Unmerged' },
            { kind: 'Changed', path: 'one.txt', worktree: 'Modified' },
            { kind: 'Changed', path: 'two.txt', index: 'Modified', worktree: 'Modified' },
            { kind: 'Changed', path: 'applied.txt', index: 'Modified' },
            { kind: 'Untracked', path: 'untracked.txt' },
          ],
        }),
      [`GET /api/repos/${repoId}/operation`]: () => json({ ...rebase, operation: kind }),
    });
    renderBanner();

    await clickOnceEnabled(button);

    expect(screen.getByRole('alertdialog').querySelector('p')?.textContent).toMatch(text);
  });

  it.each([
    ['Skip commit', 'skip', 'Skip'],
    ['Abort rebase', 'abort', 'Abort'],
  ])('%s asks again when the files are too large to copy', async (button, step, verb) => {
    const bodies: { withoutBackup: boolean }[] = [];
    let stoppedAt = rebase.stoppedAt;
    mockApi({
      [`GET /api/repos/${repoId}/status`]: () => json(status('Rebase', 1)),
      [`GET /api/repos/${repoId}/operation`]: () => json({ ...rebase, stoppedAt }),
      [`POST /api/repos/${repoId}/operation/${step}`]: async (request) => {
        const body = (await request.json()) as { withoutBackup: boolean };
        bodies.push(body);
        return body.withoutBackup
          ? json({ stoppedIn: null })
          : problem(413, 'discard-too-large', 'Too large.', { totalBytes: 3 << 20, maxBytes: 1 << 20 });
      },
    });
    const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    renderBanner(client);
    await screen.findByText('Stopped at c3c3c3c.');

    fireEvent.click(screen.getByRole('button', { name: button }));
    fireEvent.click(within(screen.getByRole('alertdialog')).getByRole('button', { name: new RegExp(verb) }));

    const question = await screen.findByRole('alertdialog', { name: `${verb} without undo?` });
    expect(question.textContent).toContain('3.0 MB, the limit is 1.0 MB');
    expect(screen.queryByRole('alert')).toBeNull();
    stoppedAt = ontoId;
    await client.invalidateQueries();
    await waitFor(() => {
      expect(screen.queryByRole('alertdialog')).toBeNull();
    });
    stoppedAt = rebase.stoppedAt;
    await client.invalidateQueries();
    fireEvent.click(await screen.findByRole('button', { name: `${verb} without undo` }));

    await waitFor(() => {
      expect(bodies.map(({ withoutBackup }) => withoutBackup)).toEqual([false, true]);
    });
    expect(screen.queryByRole('alertdialog')).toBeNull();
  });

  it("shows git's refusal to continue", async () => {
    mockApi({
      [`GET /api/repos/${repoId}/status`]: () => json(status('Rebase', 0)),
      [`GET /api/repos/${repoId}/operation`]: () => json(rebase),
      [`POST /api/repos/${repoId}/operation/continue`]: () =>
        problem(409, 'conflicts-unresolved', 'Conflicts are not resolved in: notes.txt', {
          paths: ['notes.txt'],
        }),
    });
    renderBanner();

    await clickOnceEnabled('Continue');

    expect((await screen.findByRole('alert')).textContent).toContain('notes.txt');
  });

  it('says how to end a cherry-pick that has nothing to commit', async () => {
    mockApi({
      [`GET /api/repos/${repoId}/status`]: () => json(status('CherryPick', 0)),
      [`GET /api/repos/${repoId}/operation`]: () => json({ ...rebase, operation: 'CherryPick' }),
    });
    renderBanner();

    const banner = await screen.findByRole('status', { name: 'Operation in progress' });
    expect(banner.textContent).toContain('nothing is staged: stage changes or abort the cherry-pick.');
  });

  it('continues a cherry-pick of several commits once its commit is made', async () => {
    let details: OperationDetails = {
      ...rebase,
      operation: 'CherryPick',
      incoming: ontoId,
      remaining: 2,
    };
    const calls = mockApi({
      [`GET /api/repos/${repoId}/status`]: () => json(status('CherryPick', 0)),
      [`GET /api/repos/${repoId}/operation`]: () => json(details),
      [`POST /api/repos/${repoId}/operation/continue`]: () => json({ stoppedIn: null }),
    });
    const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    renderBanner(client);

    const banner = await screen.findByRole('status', { name: 'Operation in progress' });
    await waitFor(() => {
      expect(banner.textContent).toContain('Cherry-picking b2b2b2b, then 2 more commits.');
    });
    expect(banner.textContent).toContain('stage changes, skip the commit or abort the cherry-pick.');
    expect(screen.queryByRole('button', { name: 'Continue' })).toBeNull();

    details = { ...details, incoming: null };
    await client.invalidateQueries();
    fireEvent.click(await screen.findByRole('button', { name: 'Continue' }));

    expect(banner.textContent).toContain('Cherry-picking: 2 commits left.');
    expect(screen.queryByRole('button', { name: 'Skip commit' })).toBeNull();
    await waitFor(() => {
      expect(calls).toContain(`POST /api/repos/${repoId}/operation/continue`);
    });
  });

  it.each([
    ['committed', ontoId, 'The commits made so far stay on the branch'],
    ['left out', headId, 'go back to how they were before it started'],
  ])('says what aborting does when the last commit is %s', async (last, headWhenStopped, consequence) => {
    mockApi({
      [`GET /api/repos/${repoId}/status`]: () => json(status('CherryPick', 0)),
      [`GET /api/repos/${repoId}/operation`]: () =>
        json({ ...rebase, operation: 'CherryPick', remaining: 1, headWhenStopped }),
    });
    renderBanner();

    const banner = await screen.findByRole('status', { name: 'Operation in progress' });
    await waitFor(() => {
      expect(banner.textContent).toContain(`The last one is ${last}: continue with the next one.`);
    });
    fireEvent.click(screen.getByRole('button', { name: 'Abort cherry-pick' }));

    expect(screen.getByRole('alertdialog').textContent).toContain(consequence);
  });

  it('aborts only the operation that it asked about', async () => {
    const bodies: unknown[] = [];
    let kind: 'Merge' | 'Rebase' | null = 'Merge';
    mockApi({
      [`GET /api/repos/${repoId}/status`]: () => json(status(kind, 1)),
      [`GET /api/repos/${repoId}/operation`]: () =>
        json(kind === 'Merge' ? { ...rebase, operation: kind, incoming: ontoId, stoppedAt: null } : rebase),
      [`POST /api/repos/${repoId}/operation/abort`]: async (request) => {
        bodies.push(await request.json());
        return problem(409, 'operation-moved-on', 'The merge is over.');
      },
    });
    const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    renderBanner(client);
    await clickOnceEnabled('Abort merge');

    kind = 'Rebase';
    await client.invalidateQueries();
    await screen.findByText('Stopped at c3c3c3c.');
    const dialog = screen.getByRole('alertdialog', { name: 'Abort the merge?' });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Abort' }));

    expect((await screen.findByRole('alert')).textContent).toContain('The merge is over.');
    expect(bodies).toEqual([{ operation: 'Merge', stoppedAt: ontoId, withoutBackup: false }]);

    await clickOnceEnabled('Abort rebase');
    kind = null;
    await client.invalidateQueries();
    await waitFor(() => {
      expect(screen.queryByRole('alertdialog')).toBeNull();
    });
    kind = 'Rebase';
    await client.invalidateQueries();
    await screen.findByRole('button', { name: 'Abort rebase' });
    expect(screen.queryByRole('alertdialog')).toBeNull();
  });

  it('asks before aborting a merge, and offers no Continue', async () => {
    const calls = mockApi({
      [`GET /api/repos/${repoId}/status`]: () => json(status('Merge', 0)),
      [`GET /api/repos/${repoId}/operation`]: () =>
        json({
          ...rebase,
          operation: 'Merge',
          incoming: ontoId,
          message: "Merge branch 'feature'",
          branch: null,
        }),
      [`POST /api/repos/${repoId}/operation/abort`]: () => new Response(null, { status: 204 }),
    });
    renderBanner();

    const banner = await screen.findByRole('status', { name: 'Operation in progress' });
    await waitFor(() => {
      expect(banner.textContent).toContain('Merging b2b2b2b.');
    });
    expect(banner.textContent).toContain('commit the merge in Changes');
    expect(screen.queryByRole('button', { name: 'Continue' })).toBeNull();

    fireEvent.click(screen.getByRole('button', { name: 'Abort merge' }));
    expect(calls).not.toContain(`POST /api/repos/${repoId}/operation/abort`);
    fireEvent.click(screen.getByRole('button', { name: 'Abort' }));

    await waitFor(() => {
      expect(calls).toContain(`POST /api/repos/${repoId}/operation/abort`);
    });
  });
});
