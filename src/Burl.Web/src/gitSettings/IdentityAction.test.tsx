import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { createMemoryRouter, RouterProvider } from 'react-router';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { SettingChange, SettingOrigin, SettingsOverview } from '../api/gitSettings';
import { ApiError } from '../api/problem';
import { json, mockApi, problem, type Handler } from '../test/mockApi';
import { ErrorMessage } from '../ui/ErrorMessage';

function overviewOf(
  name: string | null,
  email: string | null,
  origin: SettingOrigin = 'AllRepositories',
): SettingsOverview {
  const value = (text: string | null) => ({
    value: text,
    origin: text === null ? ('Default' as const) : origin,
    file: text === null ? null : '~/.gitconfig',
  });
  return {
    file: '.git/config',
    editable: [
      {
        name: 'UserName',
        key: 'user.name',
        choices: [],
        current: value(name),
        otherwise: null,
        isFromFile: false,
      },
      {
        name: 'UserEmail',
        key: 'user.email',
        choices: [],
        current: value(email),
        otherwise: null,
        isFromFile: false,
      },
    ],
    all: [],
  };
}

const known = overviewOf('Robin Marsh', 'robin@orchard.example');

const missing = new ApiError('commit', 409, {
  type: 'https://burl.local/problems/identity-missing',
  title: 'Name and e-mail not set',
  detail: 'git does not know your name and e-mail.',
});

function setup(
  overview: SettingsOverview,
  path = '/repo/orchard/changes',
  after = known,
  readAgain: Handler = () => json(after),
) {
  const writes: { path: string; changes: SettingChange[] }[] = [];
  const submits = vi.fn((event: React.SyntheticEvent) => {
    event.preventDefault();
  });
  const write = async (request: Request, url: URL) => {
    writes.push({
      path: url.pathname,
      changes: ((await request.json()) as { changes: SettingChange[] }).changes,
    });
    return json({ id: 'change-1', lostComments: [] });
  };
  mockApi({
    'GET /api/repos/orchard/git-settings': (request, url) =>
      writes.length === 0 ? json(overview) : readAgain(request, url),
    'POST /api/git-settings': write,
    'POST /api/repos/orchard/git-settings': write,
  });
  const element = (
    <form onSubmit={submits}>
      <ErrorMessage error={missing} />
    </form>
  );
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <RouterProvider
        router={createMemoryRouter(
          [
            { path: 'repo/:repoId/changes', element },
            { path: '/', element },
          ],
          { initialEntries: [path] },
        )}
      />
    </QueryClientProvider>,
  );
  return { writes, submits };
}

async function openDialog() {
  fireEvent.click(screen.getByRole('button', { name: 'Set name and e-mail…' }));
  const dialog = within(await screen.findByRole('dialog', { name: 'Set your name and e-mail' }));
  await waitFor(() => {
    expect(document.activeElement?.tagName).toBe('INPUT');
  });
  return dialog;
}

describe('IdentityAction', () => {
  afterEach(() => {
    cleanup();
    vi.unstubAllGlobals();
  });

  it('sets both for all repositories at once', async () => {
    const { writes, submits } = setup(overviewOf(null, null));
    const dialog = await openDialog();
    const save = dialog.getByRole<HTMLButtonElement>('button', { name: 'Save' });

    fireEvent.change(dialog.getByLabelText('Name'), { target: { value: ' Robin Marsh ' } });
    expect(save.disabled).toBe(true);
    fireEvent.change(dialog.getByLabelText('E-mail'), { target: { value: 'robin@orchard.example' } });
    fireEvent.keyDown(dialog.getByLabelText('E-mail'), { key: 'Enter' });

    const saved = await screen.findByText('Your name and e-mail are set now. Try it again.');
    await waitFor(() => {
      expect(document.activeElement).toBe(saved);
    });
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(writes).toEqual([
      {
        path: '/api/git-settings',
        changes: [
          { name: 'UserName', value: 'Robin Marsh' },
          { name: 'UserEmail', value: 'robin@orchard.example' },
        ],
      },
    ]);
    expect(submits).not.toHaveBeenCalled();
  });

  it('asks only for the one that is missing, also for this repository alone', async () => {
    const { writes } = setup(overviewOf('Robin Marsh', null));
    const dialog = await openDialog();
    expect(dialog.queryByLabelText('Name')).toBeNull();

    fireEvent.change(dialog.getByLabelText('E-mail'), { target: { value: 'robin@orchard.example' } });
    fireEvent.click(dialog.getByLabelText('Only for this repository'));
    fireEvent.click(dialog.getByRole('button', { name: 'Save' }));

    await waitFor(() => {
      expect(writes).toEqual([
        {
          path: '/api/repos/orchard/git-settings',
          changes: [{ name: 'UserEmail', value: 'robin@orchard.example' }],
        },
      ]);
    });
  });

  it('does not call them set while the repository has an empty value of its own', async () => {
    const { writes } = setup(overviewOf(null, null), undefined, overviewOf('Robin Marsh', ''));
    const dialog = await openDialog();
    fireEvent.change(dialog.getByLabelText('Name'), { target: { value: 'Robin Marsh' } });
    fireEvent.change(dialog.getByLabelText('E-mail'), { target: { value: 'robin@orchard.example' } });
    fireEvent.click(dialog.getByRole('button', { name: 'Save' }));

    expect((await dialog.findByRole('alert')).textContent).toContain('empty value of its own');
    expect(dialog.getByLabelText<HTMLInputElement>('Only for this repository').checked).toBe(true);
    expect(dialog.queryByLabelText('Name')).toBeNull();
    fireEvent.click(dialog.getByRole('button', { name: 'Save' }));

    await waitFor(() => {
      expect(writes[1]).toEqual({
        path: '/api/repos/orchard/git-settings',
        changes: [{ name: 'UserEmail', value: 'robin@orchard.example' }],
      });
    });
  });

  it('offers the repository first when an empty value of its own would hide the one for all', async () => {
    const { writes } = setup(overviewOf('', '', 'Repository'));
    const dialog = await openDialog();

    expect(dialog.getByLabelText<HTMLInputElement>('Only for this repository').checked).toBe(true);
    expect(dialog.getByText(/^This repository has an empty value of its own/)).toBeTruthy();
    fireEvent.change(dialog.getByLabelText('Name'), { target: { value: 'Robin Marsh' } });
    fireEvent.change(dialog.getByLabelText('E-mail'), { target: { value: 'robin@orchard.example' } });
    fireEvent.click(dialog.getByRole('button', { name: 'Save' }));

    await screen.findByText('Your name and e-mail are set now. Try it again.');
    expect(writes.map((write) => write.path)).toEqual(['/api/repos/orchard/git-settings']);
  });

  it('does not call them set, or missing, when it cannot read them again', async () => {
    setup(overviewOf('Robin Marsh', null), undefined, known, () =>
      problem(409, 'git-config-unreadable', 'The config file cannot be read.'),
    );
    const dialog = await openDialog();
    fireEvent.change(dialog.getByLabelText('E-mail'), { target: { value: 'robin@orchard.example' } });
    fireEvent.click(dialog.getByRole('button', { name: 'Save' }));

    expect((await dialog.findByRole('alert')).textContent).toContain('The config file cannot be read.');
    await waitFor(() => {
      expect(dialog.getByRole<HTMLButtonElement>('button', { name: 'Save' }).disabled).toBe(false);
    });
    expect(dialog.queryByText(/empty value of its own/)).toBeNull();
    expect(screen.queryByText('Your name and e-mail are set now. Try it again.')).toBeNull();
  });

  it('stays open until it knows whether they are set', async () => {
    let answer: (() => void) | undefined;
    const answered = new Promise<void>((resolve) => {
      answer = resolve;
    });
    setup(overviewOf('Robin Marsh', null), undefined, known, async () => {
      await answered;
      return json(known);
    });
    const dialog = await openDialog();
    fireEvent.change(dialog.getByLabelText('E-mail'), { target: { value: 'robin@orchard.example' } });
    fireEvent.click(dialog.getByRole('button', { name: 'Save' }));

    const cancel = await dialog.findByRole<HTMLButtonElement>('button', { name: 'Cancel' });
    await waitFor(() => {
      expect(cancel.disabled).toBe(true);
    });
    fireEvent.keyDown(cancel, { key: 'Escape' });
    expect(screen.getByRole('dialog', { name: 'Set your name and e-mail' })).toBeTruthy();

    answer?.();
    await screen.findByText('Your name and e-mail are set now. Try it again.');
  });

  it('writes nothing when both have been set meanwhile', async () => {
    const { writes } = setup(overviewOf('Robin Marsh', 'robin@orchard.example'));
    fireEvent.click(screen.getByRole('button', { name: 'Set name and e-mail…' }));

    fireEvent.click(await screen.findByRole('button', { name: 'OK' }));

    await screen.findByText('Your name and e-mail are set now. Try it again.');
    expect(writes).toEqual([]);
  });

  it('is not offered outside the tab of a repository', () => {
    setup(overviewOf(null, null), '/');

    expect(screen.queryByRole('button', { name: 'Set name and e-mail…' })).toBeNull();
  });
});
