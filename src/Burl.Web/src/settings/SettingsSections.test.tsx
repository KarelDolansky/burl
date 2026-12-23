import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { EditorInfo, EditorSettings } from '../api/editor';
import type { Preferences, Settings } from '../api/settings';
import { json, mockApi, problem } from '../test/mockApi';
import { EditorSettingsForm } from './EditorSettingsForm';
import { PreferenceSettings } from './PreferenceSettings';
import { RecentSettings } from './RecentSettings';

const preferences: Preferences = {
  theme: 'System',
  darkTheme: 'Graphite',
  codeFont: '',
  codeFontSize: 12.5,
  diffLayout: 'SideBySide',
  highlight: 'Words',
  whitespace: 'None',
  collapseUnchanged: true,
  contextLines: 4,
  syncScroll: true,
  wordWrap: false,
  syntaxHighlighting: true,
  changeListLayout: 'Flat',
  annotateAuthor: true,
  annotateDate: true,
  annotateCommit: false,
  fetchInBackground: false,
  checkForUpdates: true,
};

const editorInfo: EditorInfo = {
  name: 'Visual Studio Code',
  source: 'Detected',
  supportsLine: true,
  isTerminal: false,
  problem: null,
  terminal: { name: 'Konsole', problem: null },
  presets: [
    { id: 'vscode', name: 'Visual Studio Code', isTerminal: false, installed: true },
    { id: 'vim', name: 'Vim', isTerminal: true, installed: false },
  ],
};

function settings(editor: EditorSettings = {}): Settings {
  return {
    preferences,
    recentRepositories: [
      { path: '/work/app', name: 'app', exists: true },
      { path: '/work/old', name: 'old', exists: false },
    ],
    editor,
    keyboardShortcuts: { overrides: {} },
    savedRepositories: [],
  };
}

function renderWith(children: ReactNode) {
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      {children}
    </QueryClientProvider>,
  );
}

describe('settings sections', () => {
  afterEach(() => {
    cleanup();
    vi.unstubAllGlobals();
  });

  it('saves a preference as soon as it changes', async () => {
    const saved: Preferences[] = [];
    mockApi({
      'GET /api/settings': () => json(settings()),
      'PUT /api/settings/preferences': async (request) => {
        const body = (await request.json()) as Preferences;
        saved.push(body);
        return json(body);
      },
    });
    renderWith(<PreferenceSettings />);

    fireEvent.change(await screen.findByLabelText('Theme'), { target: { value: 'Dark' } });
    fireEvent.change(screen.getByLabelText('Dark theme'), { target: { value: 'Slate' } });
    fireEvent.click(screen.getByLabelText('Wrap long lines'));

    await waitFor(() => {
      expect(saved.at(-1)).toMatchObject({ theme: 'Dark', darkTheme: 'Slate', wordWrap: true });
    });
  });

  it('saves a font size in range when the field is left and drops one out of range', async () => {
    const saved: Preferences[] = [];
    mockApi({
      'GET /api/settings': () => json(settings()),
      'PUT /api/settings/preferences': async (request) => {
        const body = (await request.json()) as Preferences;
        saved.push(body);
        return json(body);
      },
    });
    renderWith(<PreferenceSettings />);
    const size = await screen.findByLabelText('Code font size');

    fireEvent.change(size, { target: { value: '40' } });
    fireEvent.blur(size);
    expect((size as HTMLInputElement).value).toBe('12.5');
    fireEvent.change(size, { target: { value: '15' } });
    fireEvent.keyDown(size, { key: 'Enter' });

    await waitFor(() => {
      expect(saved.map((body) => body.codeFontSize)).toEqual([15]);
    });
  });

  it('shows the editor files open in, saves a chosen editor and tests it', async () => {
    let stored: EditorSettings = {};
    const calls = mockApi({
      'GET /api/settings': () => json(settings(stored)),
      'GET /api/editor': () => json(editorInfo),
      'PUT /api/settings/editor': async (request) => {
        stored = (await request.json()) as EditorSettings;
        return json(stored);
      },
      'POST /api/editor/test': () => new Response(null, { status: 204 }),
    });
    renderWith(<EditorSettingsForm />);

    expect(await screen.findByText(/Files open in/)).toHaveProperty(
      'textContent',
      'Files open in Visual Studio Code (detected).',
    );
    fireEvent.click(screen.getByLabelText('A known editor'));
    fireEvent.change(screen.getByLabelText('Known editor'), { target: { value: 'vim' } });
    expect(screen.getByRole('button', { name: 'Test' })).toHaveProperty('disabled', true);
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));

    await waitFor(() => {
      expect(stored).toEqual({ preset: 'vim', command: null, terminalCommand: null });
    });
    await waitFor(() => {
      expect(screen.getByRole('button', { name: 'Test' })).toHaveProperty('disabled', false);
    });
    fireEvent.click(screen.getByRole('button', { name: 'Test' }));

    expect(await screen.findByText('Opened a sample file.')).toBeTruthy();
    expect(calls).toContain('POST /api/editor/test');
  });

  it('shows why the editor settings were refused', async () => {
    mockApi({
      'GET /api/settings': () => json(settings()),
      'GET /api/editor': () => json(editorInfo),
      'PUT /api/settings/editor': () =>
        problem(400, 'invalid-editor-settings', 'The editor command needs an argument with {file}.'),
    });
    renderWith(<EditorSettingsForm />);

    fireEvent.click(await screen.findByLabelText('A command'));
    fireEvent.change(screen.getByLabelText('Command'), { target: { value: 'my-editor' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));

    expect(await screen.findByText('The editor command needs an argument with {file}.')).toBeTruthy();
  });

  it('removes a recent repository', async () => {
    const calls = mockApi({
      'GET /api/settings': () => json(settings()),
      'DELETE /api/settings/recent': () =>
        json({ ...settings(), recentRepositories: [settings().recentRepositories[0]] }),
    });
    renderWith(<RecentSettings />);
    const list = await screen.findByRole('list', { name: 'Recent repositories' });
    expect(within(list).getByText('/work/old (missing)')).toBeTruthy();

    fireEvent.click(screen.getByRole('button', { name: 'Remove /work/old from the recent repositories' }));

    await waitFor(() => {
      expect(within(list).queryByText('/work/old (missing)')).toBeNull();
    });
    expect(calls).toContain('DELETE /api/settings/recent?path=%2Fwork%2Fold');
  });
});
