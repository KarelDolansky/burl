import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { createMemoryRouter, RouterProvider } from 'react-router';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type {
  EditableSettingState,
  ListedSetting,
  SettingChange,
  SettingsOverview,
  SettingValue,
} from '../api/gitSettings';
import { json, mockApi, problem, type Handler } from '../test/mockApi';
import { GitSettingsPage } from './GitSettingsPage';

const userFile = '~/.gitconfig';
const ofGit = (value: string | null): SettingValue => ({ value, origin: 'Default', file: null });
const ofUser = (value: string): SettingValue => ({ value, origin: 'AllRepositories', file: userFile });
const ofRepository = (value: string): SettingValue => ({ value, origin: 'Repository', file: '.git/config' });

const name = (current: SettingValue, otherwise: SettingValue | null): EditableSettingState => ({
  name: 'UserName',
  key: 'user.name',
  choices: [],
  current,
  otherwise,
  isFromFile: otherwise !== null,
});

const prune = (current: SettingValue, otherwise: SettingValue | null): EditableSettingState => ({
  name: 'FetchPrune',
  key: 'fetch.prune',
  choices: ['true', 'false'],
  current,
  otherwise,
  isFromFile: otherwise !== null,
});

const listed = (key: string, value: string | null, more: Partial<ListedSetting> = {}): ListedSetting => ({
  key,
  value,
  origin: 'AllRepositories',
  file: userFile,
  isOverridden: false,
  runsProgram: false,
  ...more,
});

const repository = (id: string, remote: string | null = null) => ({
  id,
  workingTree: `/work/${id}`,
  gitDirectory: `/work/${id}/.git`,
  isBare: false,
  isPartialClone: false,
  trust: {
    isTrusted: true,
    isRestricted: false,
    commandSettings: [],
    allowsWrites: true,
    writeCommandSettings: [],
  },
  location: `/work/${id}`,
  remote,
});

function setup({
  url = '/git-settings',
  overview,
  repositories = [],
  handlers = {},
}: {
  url?: string;
  overview: SettingsOverview;
  repositories?: ReturnType<typeof repository>[];
  handlers?: Record<string, Handler>;
}) {
  const changes: SettingChange[][] = [];
  const change: Handler = async (request) => {
    changes.push(((await request.json()) as { changes: SettingChange[] }).changes);
    return json({ id: 'change-1', lostComments: [] });
  };
  const calls = mockApi({
    'GET /api/repos': () => json(repositories),
    'GET /api/git-settings': () => json(overview),
    'GET /api/repos/orchard/git-settings': () => json(overview),
    'POST /api/git-settings': change,
    'POST /api/repos/orchard/git-settings': change,
    ...handlers,
  });
  const router = createMemoryRouter([{ path: 'git-settings', element: <GitSettingsPage /> }], {
    initialEntries: [url],
  });
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <RouterProvider router={router} />
    </QueryClientProvider>,
  );
  return { calls, changes, router };
}

const rowOf = (label: string) => screen.findByRole('form', { name: label });

describe('GitSettingsPage', () => {
  afterEach(() => {
    cleanup();
    vi.unstubAllGlobals();
  });

  it('writes a value only when it is saved', async () => {
    const { changes } = setup({
      overview: { file: userFile, editable: [prune(ofGit('false'), null)], all: [] },
    });
    const row = within(await rowOf('Forget branches deleted on the server'));
    const select = row.getByRole<HTMLSelectElement>('combobox');
    expect(select.selectedOptions[0]?.text).toBe('Not set (git: no)');
    expect(row.queryByRole('button', { name: 'Save' })).toBeNull();

    fireEvent.change(select, { target: { value: 'true' } });
    fireEvent.blur(select);
    fireEvent.keyDown(select, { key: 'Escape' });
    expect(select.selectedOptions[0]?.text).toBe('Not set (git: no)');
    fireEvent.change(select, { target: { value: 'true' } });
    expect(changes).toEqual([]);

    fireEvent.click(row.getByRole('button', { name: 'Save' }));
    await waitFor(() => {
      expect(changes).toEqual([[{ name: 'FetchPrune', value: 'true' }]]);
    });
  });

  it('does not save an empty text', async () => {
    const { changes } = setup({
      overview: { file: userFile, editable: [name(ofUser('Alex Novak'), ofGit(null))], all: [] },
    });
    const row = within(await rowOf('Name'));

    fireEvent.change(row.getByLabelText('Name'), { target: { value: '  ' } });
    expect(row.getByRole<HTMLButtonElement>('button', { name: 'Save' }).disabled).toBe(true);
    fireEvent.submit(await rowOf('Name'));

    fireEvent.click(row.getByRole('button', { name: 'Cancel' }));
    expect(row.getByLabelText<HTMLInputElement>('Name').value).toBe('Alex Novak');
    expect(changes).toEqual([]);
  });

  it('keeps a value that Burl does not offer', async () => {
    setup({ overview: { file: userFile, editable: [prune(ofUser('sometimes'), ofGit('false'))], all: [] } });
    const row = within(await rowOf('Forget branches deleted on the server'));

    const select = row.getByRole<HTMLSelectElement>('combobox');
    expect([...select.options].map((option) => option.text)).toEqual(['sometimes', 'Yes', 'No']);
    expect(select.value).toBe('sometimes');
  });

  it('takes a value of the repository out, and says what holds without it', async () => {
    const { changes } = setup({
      url: '/git-settings?repo=orchard',
      repositories: [repository('orchard')],
      overview: { file: '.git/config', editable: [name(ofRepository('Robin'), ofUser('Alex'))], all: [] },
    });
    const row = await rowOf('Name');
    expect(row.textContent).toContain('This repository');
    expect(row.textContent).toContain('instead of Alex');

    fireEvent.click(within(row).getByRole('button', { name: 'Remove' }));
    await waitFor(() => {
      expect(changes).toEqual([[{ name: 'UserName', value: null }]]);
    });
    expect((await screen.findByRole('region', { name: 'Changed' })).textContent).toContain(
      'is not set there',
    );
  });

  it('says when another file holds instead of the one that Burl changes', async () => {
    const included = { ...ofUser('Alex'), file: '~/work.inc' };
    setup({
      overview: { file: userFile, editable: [{ ...name(included, included), isFromFile: false }], all: [] },
    });

    const row = await rowOf('Name');
    expect(row.textContent).toContain('~/work.inc');
    expect(row.textContent).toContain('It is also in ~/.gitconfig, without effect.');
    expect(within(row).getByRole('button', { name: 'Remove' })).toBeTruthy();
  });

  it('shows a refusal at its setting and keeps what was typed', async () => {
    setup({
      overview: {
        file: userFile,
        editable: [name(ofUser('Alex'), ofGit(null)), prune(ofGit('false'), null)],
        all: [],
      },
      handlers: {
        'POST /api/git-settings': () =>
          problem(409, 'git-setting-not-changed', 'git reads another file later.'),
      },
    });
    const row = await rowOf('Name');

    fireEvent.change(within(row).getByLabelText('Name'), { target: { value: 'Robin' } });
    fireEvent.click(within(row).getByRole('button', { name: 'Save' }));

    expect((await within(row).findByRole('alert')).textContent).toContain('git reads another file later.');
    expect(within(row).getByLabelText<HTMLInputElement>('Name').value).toBe('Robin');
    expect(screen.queryByRole('region', { name: 'Changed' })).toBeNull();

    fireEvent.click(within(row).getByRole('button', { name: 'Cancel' }));
    expect(within(row).getByLabelText<HTMLInputElement>('Name').value).toBe('Alex');
    await waitFor(() => {
      expect(within(row).queryByRole('alert')).toBeNull();
    });
  });

  it('keeps the refusal of a removal until it is dismissed, also when the search does not find the setting', async () => {
    setup({
      overview: {
        file: userFile,
        editable: [name(ofUser('Alex'), ofGit(null)), prune(ofGit('false'), null)],
        all: [],
      },
      handlers: {
        'POST /api/git-settings': () => problem(409, 'git-setting-not-changed', 'The file is read-only.'),
      },
    });
    const row = await rowOf('Name');

    fireEvent.click(within(row).getByRole('button', { name: 'Remove' }));
    expect((await within(row).findByRole('alert')).textContent).toContain('The file is read-only.');
    fireEvent.change(screen.getByLabelText('Search the settings'), { target: { value: 'server forget' } });
    expect(screen.getByRole('form', { name: 'Name' }).textContent).toContain('The file is read-only.');

    fireEvent.click(within(row).getByRole('button', { name: 'Dismiss' }));
    await waitFor(() => {
      expect(screen.queryByRole('form', { name: 'Name' })).toBeNull();
    });
  });

  it('gives the focus back to the setting that was saved', async () => {
    setup({ overview: { file: userFile, editable: [name(ofUser('Alex'), ofGit(null))], all: [] } });
    const row = within(await rowOf('Name'));
    fireEvent.change(row.getByLabelText('Name'), { target: { value: 'Robin' } });
    const save = row.getByRole('button', { name: 'Save' });
    save.focus();

    fireEvent.click(save);

    await screen.findByRole('region', { name: 'Changed' });
    await waitFor(() => {
      expect(document.activeElement).toBe(row.getByLabelText('Name'));
    });
  });

  it('does not give the focus to a setting that was saved before', async () => {
    let answer: (() => void) | undefined;
    const answered = new Promise<void>((resolve) => {
      answer = resolve;
    });
    let refuses = true;
    setup({
      overview: {
        file: userFile,
        editable: [name(ofUser('Alex'), ofGit(null)), prune(ofUser('true'), ofGit('false'))],
        all: [],
      },
      handlers: {
        'POST /api/git-settings': async () => {
          if (refuses) {
            return problem(409, 'git-setting-not-changed', 'git reads another file later.');
          }
          await answered;
          return json({ id: 'change-1', lostComments: [] });
        },
      },
    });
    const row = within(await rowOf('Name'));
    fireEvent.change(row.getByLabelText('Name'), { target: { value: 'Robin' } });
    const save = row.getByRole('button', { name: 'Save' });
    save.focus();
    fireEvent.click(save);
    await row.findByRole('alert');

    refuses = false;
    const other = within(await rowOf('Forget branches deleted on the server'));
    const remove = other.getByRole<HTMLButtonElement>('button', { name: 'Remove' });
    fireEvent.click(remove);
    await waitFor(() => {
      expect(remove.disabled).toBe(true);
    });
    save.blur();
    answer?.();

    await waitFor(() => {
      expect(document.activeElement).toBe(other.getByRole('combobox'));
    });
  });

  it('keeps the undo of the last change when another one changes nothing', async () => {
    const ids = ['change-1', null];
    setup({
      overview: { file: userFile, editable: [name(ofUser('Alex'), ofGit(null))], all: [] },
      handlers: { 'POST /api/git-settings': () => json({ id: ids.shift() ?? null, lostComments: [] }) },
    });
    const row = within(await rowOf('Name'));
    for (const value of ['Robin', 'Kim']) {
      fireEvent.change(row.getByLabelText('Name'), { target: { value } });
      fireEvent.click(row.getByRole('button', { name: 'Save' }));
      await waitFor(() => {
        expect(row.queryByRole('button', { name: 'Save' })).toBeNull();
      });
    }

    expect(ids).toEqual([]);
    expect(screen.getByRole('region', { name: 'Changed' }).textContent).toContain('Robin');
  });

  it('offers no other repository during a change, and keeps the undo of each', async () => {
    let answer: (() => void) | undefined;
    const asked = new Promise<void>((resolve) => {
      answer = resolve;
    });
    setup({
      url: '/git-settings?repo=orchard',
      repositories: [repository('orchard')],
      overview: { file: '.git/config', editable: [name(ofRepository('Alex'), ofGit(null))], all: [] },
      handlers: {
        'POST /api/repos/orchard/git-settings': async () => {
          await asked;
          return json({ id: 'change-1', lostComments: [] });
        },
      },
    });
    const row = within(await rowOf('Name'));
    fireEvent.change(row.getByLabelText('Name'), { target: { value: 'Robin' } });
    fireEvent.click(row.getByRole('button', { name: 'Save' }));
    const all = screen.getByRole<HTMLButtonElement>('button', { name: 'All my repositories' });
    await waitFor(() => {
      expect(all.disabled).toBe(true);
    });
    expect(row.getByRole('button', { name: 'Saving…' })).toBeTruthy();
    expect(screen.getByRole('form', { name: 'Name' }).getAttribute('aria-busy')).toBe('true');

    answer?.();
    await screen.findByRole('region', { name: 'Changed' });
    await waitFor(() => {
      expect(all.disabled).toBe(false);
    });
    fireEvent.click(all);
    await waitFor(() => {
      expect(screen.queryByRole('region', { name: 'Changed' })).toBeNull();
    });
    fireEvent.click(screen.getByRole('button', { name: 'This repository: orchard' }));
    expect((await screen.findByRole('region', { name: 'Changed' })).textContent).toContain('Robin');
  });

  it('undoes the last change, and says why when that is not possible', async () => {
    const undone: unknown[] = [];
    setup({
      overview: { file: userFile, editable: [name(ofUser('Alex'), ofGit(null))], all: [] },
      handlers: {
        'POST /api/git-settings/undo': async (request) => {
          undone.push(await request.json());
          return undone.length === 1
            ? problem(409, 'git-settings-not-undone', 'It has changed since.')
            : new Response(null, { status: 204 });
        },
      },
    });
    const row = within(await rowOf('Name'));
    fireEvent.change(row.getByLabelText('Name'), { target: { value: 'Robin' } });
    fireEvent.click(row.getByRole('button', { name: 'Save' }));
    const notice = await screen.findByRole('region', { name: 'Changed' });

    fireEvent.click(within(notice).getByRole('button', { name: 'Undo' }));
    expect((await within(notice).findByRole('alert')).textContent).toContain('It has changed since.');

    fireEvent.click(within(notice).getByRole('button', { name: 'Undo' }));
    await waitFor(() => {
      expect(screen.queryByRole('region', { name: 'Changed' })).toBeNull();
    });
    expect(undone).toEqual([{ id: 'change-1' }, { id: 'change-1' }]);
    expect(document.activeElement).toBe(screen.getByLabelText('Search the settings'));
  });

  it('asks for trust before it changes a repository with programs', async () => {
    let trusted = false;
    const { calls } = setup({
      url: '/git-settings?repo=orchard',
      repositories: [repository('orchard')],
      overview: { file: '.git/config', editable: [name(ofUser('Alex'), null)], all: [] },
      handlers: {
        'PUT /api/repos/orchard/trust': () => {
          trusted = true;
          return json(repository('orchard').trust);
        },
        'POST /api/repos/orchard/git-settings': () =>
          trusted
            ? json({ id: 'change-1', lostComments: [] })
            : problem(409, 'writes-not-allowed', 'Not trusted.', {
                commandSettings: [],
                writeCommandSettings: [{ key: 'hook', value: 'pre-commit', origin: '.git/hooks' }],
              }),
      },
    });
    const row = within(await rowOf('Name'));
    fireEvent.change(row.getByLabelText('Name'), { target: { value: 'Robin' } });
    fireEvent.click(row.getByRole('button', { name: 'Save' }));

    const dialog = await screen.findByRole('alertdialog', { name: 'Trust this repository to change it?' });
    expect(row.queryByRole('alert')).toBeNull();
    fireEvent.click(within(dialog).getByRole('button', { name: 'Trust and continue' }));

    await screen.findByRole('region', { name: 'Changed' });
    expect(calls.filter((call) => call === 'POST /api/repos/orchard/git-settings')).toHaveLength(2);
    expect(row.getByLabelText<HTMLInputElement>('Name').value).toBe('Alex');
    expect(row.queryByRole('button', { name: 'Save' })).toBeNull();
    expect(screen.queryByRole('alertdialog')).toBeNull();
  });

  it('gives the focus back to the setting when the question about trust is cancelled', async () => {
    setup({
      url: '/git-settings?repo=orchard',
      repositories: [repository('orchard')],
      overview: { file: '.git/config', editable: [name(ofUser('Alex'), null)], all: [] },
      handlers: {
        'POST /api/repos/orchard/git-settings': () =>
          problem(409, 'writes-not-allowed', 'Not trusted.', {
            commandSettings: [],
            writeCommandSettings: [{ key: 'hook', value: 'pre-commit', origin: '.git/hooks' }],
          }),
      },
    });
    const row = within(await rowOf('Name'));
    const field = row.getByLabelText<HTMLInputElement>('Name');
    fireEvent.change(field, { target: { value: 'Robin' } });
    fireEvent.click(row.getByRole('button', { name: 'Save' }));

    const dialog = await screen.findByRole('alertdialog', { name: 'Trust this repository to change it?' });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Cancel' }));

    await waitFor(() => {
      expect(document.activeElement).toBe(field);
    });
    expect(field.value).toBe('Robin');
    expect(row.getByRole<HTMLButtonElement>('button', { name: 'Save' }).disabled).toBe(false);
  });

  it('only shows the settings of a repository on a server', async () => {
    setup({
      url: '/git-settings?repo=orchard',
      repositories: [repository('orchard', 'server')],
      overview: { file: null, editable: [name(ofRepository('Robin'), null)], all: [] },
    });
    const row = within(await rowOf('Name'));

    expect(row.getByLabelText<HTMLInputElement>('Name').disabled).toBe(true);
    expect(row.queryByRole('button', { name: 'Remove' })).toBeNull();
    expect(screen.getByText(/because the repository is on a server/)).toBeTruthy();
  });

  it('finds settings by label, key and value', async () => {
    setup({
      overview: {
        file: userFile,
        editable: [name(ofUser('Alex Novak'), ofGit(null)), prune(ofGit('false'), null)],
        all: [listed('user.name', 'Alex Novak'), listed('alias.lg', '!git log', { runsProgram: true })],
      },
    });
    await rowOf('Name');
    const search = screen.getByLabelText('Search the settings');

    fireEvent.change(search, { target: { value: 'server FORGET' } });
    expect(screen.queryByRole('form', { name: 'Name' })).toBeNull();
    expect(screen.getByRole('form', { name: 'Forget branches deleted on the server' })).toBeTruthy();
    expect(screen.queryByRole('region', { name: /^All settings/ })).toBeNull();

    fireEvent.change(search, { target: { value: 'novak' } });
    expect(screen.getByRole('form', { name: 'Name' })).toBeTruthy();
    expect(screen.getByRole('region', { name: 'All settings (1)' })).toBeTruthy();

    fireEvent.change(search, { target: { value: 'pears' } });
    expect(screen.getByText('No setting has “pears”.')).toBeTruthy();
  });

  it('keeps a value that is not saved while the search hides its setting', async () => {
    const { changes } = setup({
      overview: {
        file: userFile,
        editable: [name(ofUser('Alex'), ofGit(null)), prune(ofGit('false'), null)],
        all: [],
      },
    });
    const row = within(await rowOf('Name'));
    fireEvent.change(row.getByLabelText('Name'), { target: { value: 'Robin' } });
    const search = screen.getByLabelText('Search the settings');

    fireEvent.change(search, { target: { value: 'server forget' } });
    expect(screen.queryByRole('form', { name: 'Name' })).toBeNull();
    fireEvent.change(search, { target: { value: '' } });

    expect(within(await rowOf('Name')).getByLabelText<HTMLInputElement>('Name').value).toBe('Robin');
    expect(changes).toEqual([]);
  });

  it('names the settings that count more where they apply', async () => {
    const remotes = ['apple', 'pear', 'plum', 'quince', 'rowan'].map((remote) =>
      listed(`remote.${remote}.prune`, 'false', { isOverridden: remote === 'apple' }),
    );
    setup({
      overview: {
        file: userFile,
        editable: [name(ofUser('Alex'), ofGit(null)), prune(ofUser('true'), ofGit('false'))],
        all: [listed('fetch.prune', 'true'), listed('remote.pear.url', '/work/pear'), ...remotes],
      },
    });
    const row = await rowOf('Forget branches deleted on the server');

    expect(row.textContent).toContain(
      'Counts more where it applies: remote.pear.prune = false, remote.plum.prune = false, remote.quince.prune = false and 1 more',
    );
    const described = within(row).getByRole('combobox').getAttribute('aria-describedby');
    expect(document.getElementById(described ?? '')?.textContent).toContain('remote.pear.prune');
    expect((await rowOf('Name')).textContent).not.toContain('Counts more');
  });

  it.each([
    ['When both sides have new commits', 'branch.main.rebase', 'true'],
    ['Name', 'author.name', 'Robin'],
    ['E-mail', 'committer.email', 'robin@orchard.example'],
  ])('names what counts more than “%s”', async (label, key, value) => {
    const editable = [
      { ...name(ofUser('Alex'), ofGit(null)) },
      { ...name(ofUser('alex@orchard.example'), ofGit(null)), name: 'UserEmail', key: 'user.email' },
      { ...prune(ofUser('false'), ofGit(null)), name: 'PullRebase', key: 'pull.rebase' },
    ] as EditableSettingState[];
    setup({ overview: { file: userFile, editable, all: [listed(key, value)] } });

    expect((await rowOf(label)).textContent).toContain(`Counts more where it applies: ${key} = ${value}`);
    expect(screen.getAllByText(/^Counts more/)).toHaveLength(1);
  });

  it('shows the new value until it has read the settings again', async () => {
    let answer: (() => void) | undefined;
    const answered = new Promise<void>((resolve) => {
      answer = resolve;
    });
    let reads = 0;
    const overviewOf = (value: string): SettingsOverview => ({
      file: userFile,
      editable: [name(ofUser(value), ofGit(null)), prune(ofUser('true'), ofGit('false'))],
      all: [],
    });
    setup({
      overview: overviewOf('Alex'),
      handlers: {
        'GET /api/git-settings': async () => {
          if (++reads === 1) {
            return json(overviewOf('Alex'));
          }
          await answered;
          return json(overviewOf('Robin'));
        },
      },
    });
    const row = within(await rowOf('Name'));
    const field = row.getByLabelText<HTMLInputElement>('Name');
    fireEvent.change(field, { target: { value: 'Robin' } });
    fireEvent.click(row.getByRole('button', { name: 'Save' }));

    await waitFor(() => {
      expect(reads).toBe(2);
    });
    expect(field.value).toBe('Robin');
    expect(screen.queryByRole('region', { name: 'Changed' })).toBeNull();
    const busy = screen
      .getAllByRole('form')
      .filter((form) => form.getAttribute('aria-busy') === 'true')
      .map((form) => form.getAttribute('aria-label'));
    expect(busy).toEqual(['Name']);
    expect(screen.getByRole('button', { name: 'Remove' })).toBeTruthy();

    answer?.();
    await screen.findByRole('region', { name: 'Changed' });
    expect(field.value).toBe('Robin');
  });

  it('forgets a value that was typed back', async () => {
    let value = 'Alex';
    setup({
      overview: { file: userFile, editable: [], all: [] },
      handlers: {
        'GET /api/git-settings': () =>
          json({ file: userFile, editable: [name(ofUser(value), ofGit(null))], all: [] }),
        'POST /api/git-settings': () => {
          value = 'Robin';
          return json({ id: 'change-1', lostComments: [] });
        },
        'POST /api/git-settings/undo': () => {
          value = 'Alex';
          return new Response(null, { status: 204 });
        },
      },
    });
    const row = within(await rowOf('Name'));
    const field = row.getByLabelText<HTMLInputElement>('Name');
    fireEvent.change(field, { target: { value: 'Robin' } });
    fireEvent.click(row.getByRole('button', { name: 'Save' }));
    const undo = within(await screen.findByRole('region', { name: 'Changed' })).getByRole('button', {
      name: 'Undo',
    });

    fireEvent.change(field, { target: { value: 'Robins' } });
    fireEvent.change(field, { target: { value: 'Robin' } });
    fireEvent.click(undo);

    await waitFor(() => {
      expect(field.value).toBe('Alex');
    });
    expect(row.queryByRole('button', { name: 'Save' })).toBeNull();
  });

  it('says what it does while a removal and its undo are written', async () => {
    let answer: (() => void) | undefined;
    const wait = () =>
      new Promise<void>((resolve) => {
        answer = resolve;
      });
    setup({
      overview: { file: userFile, editable: [name(ofUser('Alex'), ofGit(null))], all: [] },
      handlers: {
        'POST /api/git-settings': async () => {
          await wait();
          return json({ id: 'change-1', lostComments: [] });
        },
        'POST /api/git-settings/undo': async () => {
          await wait();
          return problem(409, 'git-settings-not-undone', 'It has changed since.');
        },
      },
    });
    const row = within(await rowOf('Name'));

    fireEvent.click(row.getByRole('button', { name: 'Remove' }));
    await row.findByRole('button', { name: 'Removing…' });
    answer?.();
    const notice = within(await screen.findByRole('region', { name: 'Changed' }));
    fireEvent.click(await row.findByRole('button', { name: 'Remove' }));
    await row.findByRole('button', { name: 'Removing…' });
    const undo = notice.getByRole('button', { name: 'Undo' });
    answer?.();
    await row.findByRole('button', { name: 'Remove' });
    fireEvent.click(undo);
    await notice.findByRole('button', { name: 'Undoing…' });
    expect(row.getByRole('button', { name: 'Remove' })).toBeTruthy();
    // A browser takes the focus away from a disabled button.
    (document.activeElement as HTMLElement | null)?.blur();
    answer?.();

    await notice.findByRole('alert');
    await waitFor(() => {
      expect(document.activeElement).toBe(undo);
    });
  });

  it('shows no other settings when the repository that was asked for cannot be found', async () => {
    const { calls } = setup({
      url: '/git-settings?repo=orchard',
      overview: { file: userFile, editable: [name(ofUser('Alex'), ofGit(null))], all: [] },
      handlers: { 'GET /api/repos': () => problem(500, 'unexpected', 'Something went wrong.') },
    });

    expect((await screen.findByRole('alert')).textContent).toContain('Something went wrong.');
    expect(screen.queryByRole('form')).toBeNull();
    expect(calls).not.toContain('GET /api/git-settings');
  });

  it('shows the settings for all repositories although the open ones cannot be read', async () => {
    setup({
      overview: { file: userFile, editable: [name(ofUser('Alex'), ofGit(null))], all: [] },
      handlers: { 'GET /api/repos': () => problem(500, 'unexpected', 'Something went wrong.') },
    });

    expect((await screen.findByRole('alert')).textContent).toContain('Something went wrong.');
    expect(within(await rowOf('Name')).getByLabelText<HTMLInputElement>('Name').value).toBe('Alex');
  });

  it('shows what is replaced, hidden or run, and the first of very many settings', async () => {
    const branches = Array.from({ length: 600 }, (_, n) => listed(`branch.b${String(n)}.remote`, 'origin'));
    setup({
      overview: {
        file: userFile,
        editable: [],
        all: [
          listed('user.email', 'alex@home.example', { isOverridden: true }),
          listed('user.email', 'alex@orchard.example', { origin: 'Repository' }),
          listed('http.extraheader', null),
          listed('core.editor', 'vim', { runsProgram: true }),
          ...branches,
        ],
      },
    });
    const all = await screen.findByRole('region', { name: 'All settings (604)' });
    const rows = within(all)
      .getAllByRole('row')
      .map((row) => row.textContent);

    expect(rows[1]).toBe('user.emailalex@home.exampleAll repositories, replaced by this repository');
    expect(rows[2]).toBe('user.emailalex@orchard.exampleThis repository');
    expect(rows[3]).toBe('http.extraheader••••••••All repositories secret: hidden');
    expect(rows[4]).toBe('core.editorvimAll repositories runs a command: only shown');
    expect(rows).toHaveLength(501);
    expect(all.textContent).toContain('These are the first 500.');
  });

  it('switches between all repositories and one, and offers the open ones', async () => {
    const { calls, router } = setup({
      repositories: [repository('orchard'), repository('garden')],
      overview: { file: userFile, editable: [name(ofUser('Alex'), null)], all: [] },
    });
    await rowOf('Name');

    fireEvent.change(screen.getByLabelText('One repository'), { target: { value: 'orchard' } });
    const button = await screen.findByRole('button', { name: 'This repository: orchard' });
    expect(button.getAttribute('aria-pressed')).toBe('true');
    await waitFor(() => {
      expect(calls).toContain('GET /api/repos/orchard/git-settings');
    });

    fireEvent.click(screen.getByRole('button', { name: 'All my repositories' }));
    expect(router.state.location.search).toBe('?repo=orchard&scope=all');
    fireEvent.click(screen.getByRole('button', { name: 'This repository: orchard' }));
    expect(router.state.location.search).toBe('?repo=orchard');
  });
});
