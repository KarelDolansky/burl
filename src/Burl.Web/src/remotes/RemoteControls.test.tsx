import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { queryKeys } from '../api/queryKeys';
import type { PushPreview } from '../api/remotes';
import type { RepositoryStatus } from '../api/repositories';
import { RepositoryStatesProvider } from '../app/RepositoryStatesProvider';
import { EditBuffersProvider } from '../edit/EditBuffersProvider';
import { FakeEventSource } from '../test/fakeEventSource';
import { json, mockApi, problem, type Handler } from '../test/mockApi';
import { RemoteButtons, RemotePanel } from './RemoteControls';
import { useRemoteOperations } from './useRemoteOperations';

const repoId = '00000000000000aa';

function status(
  head: string | null,
  upstream: string | null,
  ahead: number,
  behind: number,
): RepositoryStatus {
  return {
    branch: {
      commit: 'a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1',
      head,
      upstream,
      ahead: upstream === null ? null : ahead,
      behind: upstream === null ? null : behind,
      isUpstreamGone: false,
    },
    operation: null,
    leftStash: null,
    changes: { staged: 0, unstaged: 0, untracked: 0, conflicted: 0 },
    entries: [],
  };
}

function Harness() {
  const remote = useRemoteOperations(repoId);
  return (
    <>
      <RemoteButtons repoId={repoId} remote={remote} hasWorkingTree />
      <RemotePanel repoId={repoId} remote={remote} hasWorkingTree />
    </>
  );
}

function renderControls(): QueryClient {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={client}>
      <RepositoryStatesProvider>
        <EditBuffersProvider>
          <Harness />
        </EditBuffersProvider>
      </RepositoryStatesProvider>
    </QueryClientProvider>,
  );
  return client;
}

function preview(changes: Partial<PushPreview> = {}): PushPreview {
  return {
    branch: 'topic',
    commit: 'c'.repeat(40),
    addresses: ['https://example.com/repo.git'],
    fetchAddress: null,
    state: 'Missing',
    trackingBranch: 'origin/topic',
    commits: {
      count: 1,
      latest: [{ id: 'c'.repeat(40), author: 'Alice Example', subject: 'Add the parser' }],
    },
    sendsTags: false,
    ...changes,
  };
}

/** Clicks Push for a branch without an upstream and waits for the dialog to show what it would send. */
async function openPushDialog(): Promise<HTMLElement> {
  const pushButton = await screen.findByRole<HTMLButtonElement>('button', { name: 'Push' });
  await waitFor(() => {
    expect(pushButton.disabled).toBe(false);
  });
  fireEvent.click(pushButton);
  (await progressStream()).emit('ready');
  const dialog = await screen.findByRole('alertdialog', { name: 'Push topic' });
  await waitFor(() => {
    expect(within(dialog).getByRole<HTMLButtonElement>('button', { name: 'Push' }).disabled).toBe(false);
  });
  return dialog;
}

/** Records the JSON body of every call to a handler and answers with the next response. */
function sequence(bodies: unknown[], responses: (() => Response)[]): Handler {
  let call = 0;
  return async (request) => {
    bodies.push(await request.clone().json());
    const respond = responses.at(Math.min(call, responses.length - 1));
    call += 1;
    if (respond === undefined) {
      throw new Error('No response configured');
    }
    return respond();
  };
}

async function progressStream(): Promise<FakeEventSource> {
  let found: FakeEventSource | undefined;
  await waitFor(() => {
    found = FakeEventSource.open.findLast((source) => source.url.includes('/operations/'));
    expect(found).toBeDefined();
  });
  return found as FakeEventSource;
}

describe('RemoteControls', () => {
  afterEach(() => {
    cleanup();
    vi.unstubAllGlobals();
    FakeEventSource.open.length = 0;
  });

  it('shows the progress of a push and forces it with lease after a rejection when chosen', async () => {
    const bodies: unknown[] = [];
    mockApi({
      [`GET /api/repos/${repoId}/status`]: () => json(status('main', 'origin/main', 1, 0)),
      [`POST /api/repos/${repoId}/push`]: sequence(bodies, [
        () =>
          problem(409, 'push-rejected', 'Rejected', {
            branch: 'main',
            reason: 'non-fast-forward',
            output: '[rejected] (non-fast-forward)',
            replaced: {
              count: 12,
              latest: [
                { id: 'a'.repeat(40), author: 'Bob Example', subject: 'Fix the parser' },
                { id: 'b'.repeat(40), author: 'Alice Example', subject: 'Add the parser' },
              ],
              isWholeBranch: false,
            },
          }),
        () => json({ remote: 'origin', branch: 'main', upToDate: false }),
      ]),
    });
    renderControls();

    fireEvent.click(await screen.findByRole('button', { name: 'Push 1' }));
    const stream = await progressStream();
    stream.emit('ready');
    stream.emit(
      'progress',
      JSON.stringify({ text: 'Writing objects:  45% (9/20)', percent: 45, canCancel: true }),
    );

    const dialog = await screen.findByRole('alertdialog', { name: 'Push rejected' });
    expect(dialog.textContent).not.toContain('[rejected]');
    expect(dialog.textContent).toContain('A forced push deletes 12 commits from the remote branch:');
    const deleted = within(dialog).getAllByRole('listitem');
    expect(deleted.map((item) => item.textContent)).toEqual([
      'aaaaaaaFix the parserBob Example',
      'bbbbbbbAdd the parserAlice Example',
      'and 10 commits before',
    ]);
    fireEvent.click(screen.getByRole('button', { name: 'Force push' }));
    (await progressStream()).emit('ready');

    await waitFor(() => {
      expect(bodies).toHaveLength(2);
    });
    expect(bodies[0]).toMatchObject({ branch: 'main', remote: null, forceWithLease: false });
    expect(bodies[1]).toMatchObject({ branch: 'main', remote: null, forceWithLease: true });
    await waitFor(() => {
      expect(screen.queryByRole('alertdialog')).toBeNull();
    });
  });

  it('answers for the branch the question was about after another one was checked out', async () => {
    const bodies: unknown[] = [];
    let head = 'main';
    mockApi({
      [`GET /api/repos/${repoId}/status`]: () => json(status(head, `origin/${head}`, 1, 0)),
      [`POST /api/repos/${repoId}/push`]: sequence(bodies, [
        () => {
          head = 'topic';
          return problem(409, 'push-rejected', 'Rejected', {
            branch: 'main',
            reason: 'non-fast-forward',
            output: '',
            replaced: null,
          });
        },
        () => problem(409, 'branch-changed', "it was meant for the branch 'main'"),
      ]),
    });
    const client = renderControls();

    fireEvent.click(await screen.findByRole('button', { name: 'Push 1' }));
    (await progressStream()).emit('ready');
    const dialog = await screen.findByRole('alertdialog', { name: 'Push rejected' });
    expect(dialog.textContent).toContain('commits main does not have');
    await waitFor(() => {
      expect(client.getQueryData<RepositoryStatus>(queryKeys.status(repoId))?.branch.head).toBe('topic');
    });
    fireEvent.click(screen.getByRole('button', { name: 'Force push' }));
    (await progressStream()).emit('ready');

    expect((await screen.findByRole('alert')).textContent).toContain("meant for the branch 'main'");
    expect(bodies[1]).toMatchObject({ branch: 'main', forceWithLease: true });
  });

  it('says when a forced push would delete the whole history of the remote branch', async () => {
    mockApi({
      [`GET /api/repos/${repoId}/status`]: () => json(status('main', 'origin/main', 1, 1)),
      [`POST /api/repos/${repoId}/push`]: () =>
        problem(409, 'push-rejected', 'Rejected', {
          branch: 'main',
          reason: 'non-fast-forward',
          output: '',
          replaced: {
            count: 1,
            latest: [{ id: 'a'.repeat(40), author: 'Alice Example', subject: 'First' }],
            isWholeBranch: true,
          },
        }),
    });
    renderControls();

    fireEvent.click(await screen.findByRole('button', { name: 'Push 1' }));
    (await progressStream()).emit('ready');

    const dialog = await screen.findByRole('alertdialog', { name: 'Push rejected' });
    expect(dialog.textContent).toContain('main has no commit in common with the remote branch.');
    expect(dialog.textContent).toContain(
      'A forced push deletes the whole history of the remote branch, 1 commit:',
    );
  });

  it.each([
    ['fetch-first', ['Pull', 'Fetch', 'Cancel']],
    ['stale-info', ['Fetch', 'Cancel']],
    ['not-integrated', ['Pull', 'Cancel']],
  ])('does not offer to force a push that git would refuse: %s', async (reason, buttons) => {
    mockApi({
      [`GET /api/repos/${repoId}/status`]: () => json(status('main', 'origin/main', 1, 0)),
      [`POST /api/repos/${repoId}/push`]: () =>
        problem(409, 'push-rejected', 'Rejected', {
          branch: 'main',
          reason,
          output: '[rejected] (reason)',
          replaced: null,
        }),
    });
    renderControls();

    fireEvent.click(await screen.findByRole('button', { name: 'Push 1' }));
    (await progressStream()).emit('ready');

    const dialog = await screen.findByRole('alertdialog', { name: 'Push rejected' });
    expect(
      within(dialog)
        .getAllByRole('button')
        .map((button) => button.textContent),
    ).toEqual(buttons);
    expect(dialog.textContent).toContain('[rejected] (reason)');
  });

  it('forces the push to the remote the rejected push went to', async () => {
    const bodies: unknown[] = [];
    mockApi({
      [`GET /api/repos/${repoId}/status`]: () => json(status('topic', null, 0, 0)),
      [`GET /api/repos/${repoId}/remotes`]: () => json([{ name: 'backup', url: '/srv/backup.git' }]),
      [`GET /api/repos/${repoId}/push/preview`]: () => json(preview()),
      [`POST /api/repos/${repoId}/push`]: sequence(bodies, [
        () => problem(409, 'upstream-missing', 'No upstream', { branch: 'topic', upstream: null }),
        () =>
          problem(409, 'push-rejected', 'Rejected', {
            branch: 'topic',
            reason: 'non-fast-forward',
            output: '',
          }),
        () => json({ remote: 'backup', branch: 'topic', upToDate: false }),
      ]),
    });
    renderControls();

    fireEvent.click(within(await openPushDialog()).getByRole('button', { name: 'Push' }));
    (await progressStream()).emit('ready');
    fireEvent.click(await screen.findByRole('button', { name: 'Force push' }));
    (await progressStream()).emit('ready');

    await waitFor(() => {
      expect(bodies).toHaveLength(3);
    });
    expect(bodies[2]).toMatchObject({ branch: 'topic', remote: 'backup', forceWithLease: true });
  });

  it('shows git progress while an operation runs and cancels it', async () => {
    let aborted = false;
    mockApi({
      [`GET /api/repos/${repoId}/status`]: () => json(status('main', 'origin/main', 0, 0)),
      [`POST /api/repos/${repoId}/fetch`]: (request) =>
        new Promise<Response>((_, reject) => {
          request.signal.addEventListener('abort', () => {
            aborted = true;
            reject(new DOMException('Aborted', 'AbortError'));
          });
        }),
    });
    renderControls();

    fireEvent.click(await screen.findByRole('button', { name: 'Fetch' }));
    const stream = await progressStream();
    stream.emit('ready');
    stream.emit(
      'progress',
      JSON.stringify({ text: 'Receiving objects:  45% (9/20)', percent: 45, canCancel: true }),
    );

    await waitFor(() => {
      expect(screen.getByRole('status').textContent).toContain('Fetching… 45% Receiving objects');
    });
    fireEvent.click(screen.getByRole('button', { name: 'Cancel' }));

    await screen.findByRole('button', { name: 'Fetch' });
    expect(aborted).toBe(true);
    expect(screen.queryByRole('alert')).toBeNull();
  });

  it('offers no Cancel once a pull changes files', async () => {
    mockApi({
      [`GET /api/repos/${repoId}/status`]: () => json(status('main', 'origin/main', 0, 2)),
      [`POST /api/repos/${repoId}/pull`]: () => new Promise<Response>(() => undefined),
    });
    renderControls();

    fireEvent.click(await screen.findByRole('button', { name: 'Pull 2' }));
    const stream = await progressStream();
    stream.emit('ready');
    screen.getByRole('button', { name: 'Cancel' });
    stream.emit('progress', JSON.stringify({ text: 'Updating files', percent: null, canCancel: false }));

    await waitFor(() => {
      expect(screen.queryByRole('button', { name: 'Cancel' })).toBeNull();
    });
    expect(screen.getByRole('status').textContent).toContain('Pulling… Updating files');
  });

  it('asks whether to merge or rebase when the pull cannot fast-forward', async () => {
    const bodies: unknown[] = [];
    mockApi({
      [`GET /api/repos/${repoId}/status`]: () => json(status('main', 'origin/main', 1, 2)),
      [`POST /api/repos/${repoId}/pull`]: sequence(bodies, [
        () =>
          problem(409, 'pull-not-fast-forward', 'Diverged', {
            branch: 'main',
            output: 'Not possible to fast-forward',
          }),
        () => json({ stoppedIn: 'Merge' }),
      ]),
    });
    renderControls();

    fireEvent.click(await screen.findByRole('button', { name: 'Pull 2' }));
    (await progressStream()).emit('ready');
    await screen.findByRole('alertdialog', { name: 'Branches have diverged' });
    fireEvent.click(screen.getByRole('button', { name: 'Rebase' }));
    (await progressStream()).emit('ready');

    await waitFor(() => {
      expect(bodies).toHaveLength(2);
    });
    expect(bodies).toEqual([
      expect.objectContaining({ branch: 'main', mode: 'Default' }),
      expect.objectContaining({ branch: 'main', mode: 'Rebase' }),
    ]);
  });

  it('shows what a push to each remote sends and pushes the shown commit', async () => {
    const bodies: unknown[] = [];
    const answers = [
      () => problem(409, 'upstream-missing', 'No upstream', { branch: 'topic', upstream: 'origin/other' }),
      () => json({ remote: 'backup', branch: 'topic', upToDate: false }),
    ];
    mockApi({
      [`GET /api/repos/${repoId}/status`]: () => json(status('topic', 'origin/other', 0, 0)),
      [`GET /api/repos/${repoId}/remotes`]: () =>
        json([
          { name: 'backup', url: '/srv/backup.git' },
          { name: 'origin', url: 'https://example.com/repo.git' },
        ]),
      [`GET /api/repos/${repoId}/push/preview`]: ({ url }) =>
        json(
          new URL(url).searchParams.get('remote') === 'origin'
            ? preview({ commits: { count: 3, latest: preview().commits?.latest ?? [] }, sendsTags: true })
            : preview({
                state: 'HasOthers',
                addresses: ['/srv/one.git', '/srv/two.git'],
                fetchAddress: '/srv/backup.git',
                commits: { count: 0, latest: [] },
              }),
        ),
      [`POST /api/repos/${repoId}/push`]: sequence(bodies, answers),
    });
    renderControls();

    const dialog = await openPushDialog();
    expect(within(dialog).getByRole<HTMLSelectElement>('combobox', { name: 'Remote' }).value).toBe('origin');
    expect(dialog.textContent).toContain('topic tracks origin/other, which has another name.');
    expect(dialog.textContent).toContain('https://example.com/repo.git');
    expect(dialog.textContent).toContain('The push creates it.');
    expect(dialog.textContent).toContain('3 commits that origin did not have:');
    expect(dialog.textContent).toContain('push.followTags');
    expect(dialog.textContent).toContain('A branch that was deleted on origin still counts here');
    expect(dialog.textContent).not.toContain('Burl compared');
    expect(dialog.textContent).toContain('Nothing on origin is replaced or deleted.');
    const listed = within(within(dialog).getByRole('list', { name: 'Commits to push' })).getAllByRole(
      'listitem',
    );
    expect(listed.map((item) => item.textContent)).toEqual([
      'cccccccAdd the parserAlice Example',
      'and 2 commits before',
    ]);

    fireEvent.change(within(dialog).getByRole('combobox', { name: 'Remote' }), {
      target: { value: 'backup' },
    });
    await waitFor(() => {
      expect(dialog.textContent).toContain('git refuses the push while it has them.');
    });
    expect(dialog.textContent).toContain('/srv/one.git');
    expect(dialog.textContent).toContain('/srv/two.git');
    expect(dialog.textContent).toContain('what was fetched from /srv/backup.git.');
    expect(dialog.textContent).toContain('There are no new commits.');
    expect(dialog.textContent).not.toContain('push.followTags');
    fireEvent.click(within(dialog).getByRole('button', { name: 'Push' }));
    (await progressStream()).emit('ready');

    await waitFor(() => {
      expect(bodies).toHaveLength(2);
    });
    expect(bodies[1]).toMatchObject({
      branch: 'topic',
      remote: 'backup',
      commit: 'c'.repeat(40),
      forceWithLease: false,
    });
  });

  it('shows again what a push sends when the branch moved meanwhile', async () => {
    const bodies: unknown[] = [];
    let commit = 'c'.repeat(40);
    mockApi({
      [`GET /api/repos/${repoId}/status`]: () => json(status('topic', null, 0, 0)),
      [`GET /api/repos/${repoId}/remotes`]: () =>
        json([
          { name: 'fork', url: 'https://example.com/fork.git' },
          { name: 'origin', url: 'https://example.com/repo.git' },
        ]),
      [`GET /api/repos/${repoId}/push/preview`]: () =>
        json(preview({ commit, state: 'Unknown', commits: null })),
      [`POST /api/repos/${repoId}/push`]: sequence(bodies, [
        () => problem(409, 'upstream-missing', 'No upstream', { branch: 'topic', upstream: null }),
        () => problem(409, 'branch-moved', 'Branch moved', { branch: 'topic' }),
        () => json({ remote: 'fork', branch: 'topic', upToDate: false }),
      ]),
    });
    renderControls();

    const first = await openPushDialog();
    fireEvent.change(within(first).getByRole('combobox', { name: 'Remote' }), { target: { value: 'fork' } });
    await waitFor(() => {
      expect(first.textContent).toContain('Burl does not know whether fork has a branch of this name');
    });
    expect(first.textContent).toContain('Burl cannot tell which commits fork does not have.');
    expect(first.textContent).not.toContain('Nothing was pushed');
    commit = 'd'.repeat(40);
    fireEvent.click(within(first).getByRole('button', { name: 'Push' }));
    (await progressStream()).emit('ready');

    const again = await screen.findByText(/Nothing was pushed: the branch has changed/);
    const dialog = again.closest<HTMLElement>('[role=alertdialog]');
    expect(dialog).not.toBeNull();
    const button = within(dialog as HTMLElement).getByRole<HTMLButtonElement>('button', { name: 'Push' });
    await waitFor(() => {
      expect(button.disabled).toBe(false);
    });
    fireEvent.click(button);
    (await progressStream()).emit('ready');

    await waitFor(() => {
      expect(bodies).toHaveLength(3);
    });
    expect(bodies[1]).toMatchObject({ remote: 'fork', commit: 'c'.repeat(40) });
    expect(bodies[2]).toMatchObject({ remote: 'fork', commit: 'd'.repeat(40) });
  });

  it('pushes nothing while it cannot say what the push sends', async () => {
    mockApi({
      [`GET /api/repos/${repoId}/status`]: () => json(status('topic', null, 0, 0)),
      [`GET /api/repos/${repoId}/remotes`]: () =>
        json([{ name: 'origin', url: 'https://example.com/repo.git' }]),
      [`GET /api/repos/${repoId}/push/preview`]: () =>
        problem(422, 'git-refused', 'The history cannot be read'),
      [`POST /api/repos/${repoId}/push`]: () =>
        problem(409, 'upstream-missing', 'No upstream', { branch: 'topic', upstream: null }),
    });
    renderControls();

    const pushButton = await screen.findByRole<HTMLButtonElement>('button', { name: 'Push' });
    await waitFor(() => {
      expect(pushButton.disabled).toBe(false);
    });
    fireEvent.click(pushButton);
    (await progressStream()).emit('ready');

    const dialog = await screen.findByRole('alertdialog', { name: 'Push topic' });
    await within(dialog).findByText('The history cannot be read');
    expect(within(dialog).getByRole<HTMLButtonElement>('button', { name: 'Push' }).disabled).toBe(true);
  });
});
