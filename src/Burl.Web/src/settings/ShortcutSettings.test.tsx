import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { KeyboardProvider } from '../keyboard/KeyboardProvider';
import type { ShortcutOverrides } from '../keyboard/keymap';
import { useShortcutOverrides } from '../keyboard/useShortcutOverrides';
import { json, mockApi } from '../test/mockApi';
import { defaultPreferences } from '../test/preferences';
import { searcher } from '../ui/searcher';
import { SettingsSearchContext } from './settingsSearch';
import { ShortcutSettings } from './ShortcutSettings';

function Harness({ search }: { search: string }) {
  const { overrides } = useShortcutOverrides();
  return (
    <KeyboardProvider overrides={overrides}>
      <SettingsSearchContext value={searcher(search)}>
        <ShortcutSettings />
      </SettingsSearchContext>
    </KeyboardProvider>
  );
}

function setup(initial: ShortcutOverrides = {}, search = '') {
  let stored: ShortcutOverrides = initial;
  const saved: ShortcutOverrides[] = [];
  mockApi({
    'GET /api/settings': () =>
      json({
        preferences: defaultPreferences,
        recentRepositories: [],
        keyboardShortcuts: { overrides: stored },
      }),
    'PUT /api/settings/keyboard-shortcuts': async (request) => {
      stored = ((await request.json()) as { overrides: ShortcutOverrides }).overrides;
      saved.push(stored);
      return json({ overrides: stored });
    },
  });
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <Harness search={search} />
    </QueryClientProvider>,
  );
  return saved;
}

function row(title: string): HTMLElement {
  const header = screen.getByRole('rowheader', { name: new RegExp(`^${title}`) });
  const element = header.closest('tr');
  if (element === null) {
    throw new Error(`No row for ${title}`);
  }
  return element;
}

describe('ShortcutSettings', () => {
  afterEach(() => {
    cleanup();
    vi.unstubAllGlobals();
  });

  it('lists the commands by category', async () => {
    setup();

    expect(await screen.findByRole('columnheader', { name: 'Tabs' })).toBeDefined();
    expect(within(row('Next tab')).getByText('Ctrl+Tab')).toBeDefined();
    expect(within(row('Next tab')).getByText('Ctrl+PageDown')).toBeDefined();
  });

  it('lists only the commands that the search finds, by a combination too', async () => {
    setup({}, 'ctrl+w');

    expect((await screen.findAllByRole('rowheader')).map((header) => header.textContent)).toEqual([
      'Close tab',
    ]);
  });

  it('records a new combination and saves only the change', async () => {
    const saved = setup();
    await screen.findByRole('columnheader', { name: 'Tabs' });

    fireEvent.click(screen.getByRole('button', { name: 'Add a shortcut to Close tab' }));
    const recorder = screen.getByRole('textbox', { name: 'New shortcut for Close tab' });
    fireEvent.keyDown(recorder, { key: 'Control', code: 'ControlLeft', ctrlKey: true });
    fireEvent.keyDown(recorder, { key: 'F4', code: 'F4', ctrlKey: true });

    await waitFor(() => {
      expect(saved).toEqual([{ 'tab.close': ['Ctrl+W', 'Ctrl+F4'] }]);
    });
    expect(within(row('Close tab')).getByText('Ctrl+F4')).toBeDefined();
    expect(within(row('Close tab')).getByRole('button', { name: 'Reset Close tab' })).toBeDefined();
  });

  it('asks before taking a combination from another command', async () => {
    const saved = setup();
    await screen.findByRole('columnheader', { name: 'Tabs' });

    fireEvent.click(screen.getByRole('button', { name: 'Add a shortcut to Settings' }));
    fireEvent.keyDown(screen.getByRole('textbox', { name: 'New shortcut for Settings' }), {
      key: 'w',
      code: 'KeyW',
      ctrlKey: true,
    });

    const alert = screen.getByRole('alert');
    expect(alert.textContent).toContain('Ctrl+W is the shortcut of Close tab. Use it for Settings instead?');
    expect(saved).toEqual([]);
    fireEvent.click(within(alert).getByRole('button', { name: 'Replace' }));

    await waitFor(() => {
      expect(saved).toEqual([{ 'tab.close': [], 'app.settings': ['Ctrl+,', 'Ctrl+W'] }]);
    });
    expect(within(row('Close tab')).queryByText('Ctrl+W')).toBeNull();
  });

  it('cancels recording with Escape', async () => {
    const saved = setup();
    await screen.findByRole('columnheader', { name: 'Tabs' });

    fireEvent.click(screen.getByRole('button', { name: 'Add a shortcut to Close tab' }));
    fireEvent.keyDown(screen.getByRole('textbox', { name: 'New shortcut for Close tab' }), {
      key: 'Escape',
      code: 'Escape',
    });

    expect(screen.queryByRole('textbox', { name: 'New shortcut for Close tab' })).toBeNull();
    expect(saved).toEqual([]);
  });

  it('removes, resets one and resets all', async () => {
    const saved = setup({ 'tab.close': ['Ctrl+F4'], 'app.settings': [] });
    await screen.findByRole('columnheader', { name: 'Tabs' });

    fireEvent.click(screen.getByRole('button', { name: 'Remove Ctrl+PageDown from Next tab' }));
    await waitFor(() => {
      expect(saved.at(-1)).toEqual({
        'tab.close': ['Ctrl+F4'],
        'app.settings': [],
        'tab.next': ['Ctrl+Tab'],
      });
    });

    fireEvent.click(screen.getByRole('button', { name: 'Reset Close tab' }));
    await waitFor(() => {
      expect(saved.at(-1)).toEqual({ 'app.settings': [], 'tab.next': ['Ctrl+Tab'] });
    });

    fireEvent.click(screen.getByRole('button', { name: 'Reset all…' }));
    fireEvent.click(screen.getByRole('button', { name: 'Reset all' }));
    await waitFor(() => {
      expect(saved.at(-1)).toEqual({});
    });
    expect(within(row('Settings')).getByText('Ctrl+,')).toBeDefined();
    expect(screen.getByRole('button', { name: 'Reset all…' })).toHaveProperty('disabled', true);
  });
});
