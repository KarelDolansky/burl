import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { createMemoryRouter, RouterProvider } from 'react-router';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { KeyboardProvider } from '../keyboard/KeyboardProvider';
import { noOverrides } from '../keyboard/keymap';
import { json, mockApi } from '../test/mockApi';
import { defaultPreferences } from '../test/preferences';
import { SettingsPage } from './SettingsPage';

async function setup() {
  mockApi({
    'GET /api/settings': () =>
      json({
        preferences: defaultPreferences,
        recentRepositories: [
          { path: '/work/orchard', name: 'orchard', exists: true },
          { path: '/work/meadow', name: 'meadow', exists: true },
        ],
        editor: {},
        keyboardShortcuts: { overrides: {} },
        savedRepositories: [],
      }),
    'GET /api/app/info': () => json({ version: '1.2.3', isOnWayland: true }),
    'GET /api/editor': () =>
      json({
        name: 'Visual Studio Code',
        source: 'Detected',
        supportsLine: true,
        isTerminal: false,
        problem: null,
        terminal: { name: 'Konsole', problem: null },
        presets: [{ id: 'vim', name: 'Vim', isTerminal: true, installed: false }],
      }),
    'GET /api/github/account': () =>
      json({ enabled: true, login: null, canSignIn: true, cliInstalled: false, usesCliSignIn: false }),
  });
  const router = createMemoryRouter(
    [
      { path: '/settings', element: <SettingsPage /> },
      { path: '/git-settings', element: null },
    ],
    { initialEntries: ['/settings'] },
  );
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <KeyboardProvider overrides={noOverrides}>
        <RouterProvider router={router} />
      </KeyboardProvider>
    </QueryClientProvider>,
  );
  await screen.findByRole('region', { name: 'Keyboard shortcuts' });
  await screen.findByRole('button', { name: 'Sign in to GitHub' });
  await screen.findByRole('radio', { name: 'Automatic' });
  await screen.findByRole('region', { name: 'Window' });
  return router;
}

const field = () => screen.getByRole<HTMLInputElement>('searchbox', { name: 'Search the settings' });
const search = (value: string) => {
  fireEvent.change(field(), { target: { value } });
};
const sections = () =>
  screen
    .queryAllByRole('region')
    .map((region) => within(region).getByRole('heading', { level: 2 }).textContent);

describe('SettingsPage', () => {
  afterEach(() => {
    cleanup();
    vi.unstubAllGlobals();
  });

  it('shows everything until something is searched', async () => {
    await setup();

    expect(document.activeElement).toBe(field());
    expect(sections()).toEqual([
      'Appearance',
      'Diff viewer',
      'Changes and annotate',
      'Remotes',
      'Updates',
      'Window',
      'External editor',
      'Recent repositories',
      'Git',
      'GitHub',
      'Keyboard shortcuts',
    ]);
    expect(screen.queryByText(/^No setting of Burl/)).toBeNull();
  });

  it('shows the settings with every word of the search', async () => {
    await setup();

    search('FONT size');
    expect(sections()).toEqual(['Appearance']);
    expect(screen.getByLabelText('Font size')).toBeTruthy();
    expect(screen.getByLabelText('Code font size')).toBeTruthy();
    expect(screen.queryByLabelText('Code font')).toBeNull();
    expect(screen.queryByLabelText('Theme')).toBeNull();

    search('');
    expect(sections()).toHaveLength(11);
  });

  it('finds settings by their section, their choices and other words for them', async () => {
    await setup();

    search('diff viewer');
    expect(screen.getByLabelText('Context lines')).toBeTruthy();
    expect(screen.getByLabelText('Wrap long lines')).toBeTruthy();

    search('graphite');
    expect(screen.getByLabelText('Dark theme')).toBeTruthy();
    expect(screen.queryByLabelText('Theme')).toBeNull();

    search('word wrap');
    expect(sections()).toEqual(['Diff viewer']);
    expect(screen.getByLabelText('Wrap long lines')).toBeTruthy();

    search('screen');
    expect(screen.getByLabelText('Remember the monitor')).toBeTruthy();

    search('konsole vim');
    expect(sections()).toEqual([]);
    search('vim');
    expect(sections()).toEqual(['External editor']);
  });

  it('finds shortcuts and recent repositories one by one', async () => {
    await setup();

    search('ctrl+w');
    expect(screen.getAllByRole('rowheader').map((header) => header.textContent)).toEqual(['Close tab']);

    search('orchard');
    expect(sections()).toEqual(['Recent repositories']);
    expect(screen.getByText('/work/orchard')).toBeTruthy();
    expect(screen.queryByText('/work/meadow')).toBeNull();

    search('recent repositories');
    expect(screen.getByText('/work/meadow')).toBeTruthy();
  });

  it('keeps what is not saved while the search hides it', async () => {
    await setup();
    fireEvent.click(screen.getByRole('radio', { name: 'A command' }));
    fireEvent.change(screen.getByLabelText('Command'), { target: { value: 'my-editor {file}' } });

    search('theme');
    expect(screen.queryByLabelText('Command')).toBeNull();
    search('');

    expect(screen.getByLabelText<HTMLInputElement>('Command').value).toBe('my-editor {file}');
  });

  it('names the settings of git that are found and takes the search there', async () => {
    const router = await setup();

    search('sign tags');
    expect(sections()).toEqual(['Git']);
    expect(screen.getByText('Found there: Sign tags')).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: 'Git settings…' }));

    expect(router.state.location.pathname + router.state.location.search).toBe(
      '/git-settings?search=sign+tags',
    );
  });

  it.each(['git settings', 'git signing'])(
    'opens the settings of git without the search “%s”',
    async (text) => {
      const router = await setup();

      search(text);
      expect(screen.queryByText(/^Found there/)).toBeNull();
      fireEvent.click(screen.getByRole('button', { name: 'Git settings…' }));

      expect(router.state.location.search).toBe('');
    },
  );

  it('offers to look in the settings of git when it finds nothing', async () => {
    const router = await setup();

    search(' core.pager ');
    expect(sections()).toEqual([]);
    expect(screen.getByText('No setting of Burl has “core.pager”.')).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: 'Search the git settings…' }));

    expect(router.state.location.search).toBe('?search=core.pager');
  });

  it('goes back to the search when the settings are asked for again', async () => {
    const router = await setup();
    search('theme');
    screen.getByLabelText('Theme').focus();

    await act(() => router.navigate('/settings', { replace: true }));

    expect(document.activeElement).toBe(field());
    expect(field().value).toBe('theme');
  });
});
