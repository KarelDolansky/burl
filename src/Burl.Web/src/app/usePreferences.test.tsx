import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, renderHook, waitFor } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { queryKeys } from '../api/queryKeys';
import type { Preferences, Settings } from '../api/settings';
import { json, mockApi, problem, type Handler } from '../test/mockApi';
import { usePreferences } from './usePreferences';

const defaults: Preferences = {
  theme: 'System',
  darkTheme: 'Graphite',
  codeFont: '',
  codeFontSize: 12.5,
  diffLayout: 'SideBySide',
  highlight: 'Words',
  whitespace: 'None',
  collapseUnchanged: false,
  contextLines: 3,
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

function renderPreferences(handlers: Record<string, Handler>) {
  const calls = mockApi(handlers);
  const client = new QueryClient();
  const wrapper = ({ children }: { children: ReactNode }) => (
    <QueryClientProvider client={client}>{children}</QueryClientProvider>
  );
  const hook = renderHook(() => usePreferences(), { wrapper });
  return { client, hook, calls };
}

describe('usePreferences', () => {
  afterEach(() => {
    vi.unstubAllGlobals();
  });

  it('keeps quick changes of different preferences together', async () => {
    let stored = defaults;
    const { client, hook } = renderPreferences({
      'GET /api/settings': () => json({ preferences: stored, recentRepositories: [] }),
      'PUT /api/settings/preferences': async (request) => {
        stored = (await request.json()) as Preferences;
        return json(stored);
      },
    });
    await waitFor(() => {
      expect(hook.result.current.preferences).toBeDefined();
    });

    act(() => {
      hook.result.current.update({ highlight: 'Lines' });
      hook.result.current.update({ wordWrap: true });
    });

    expect(client.getQueryData<Settings>(queryKeys.settings)?.preferences).toMatchObject({
      highlight: 'Lines',
      wordWrap: true,
    });
    await waitFor(() => {
      expect(client.isMutating()).toBe(0);
      expect(client.isFetching()).toBe(0);
    });
    expect(stored).toMatchObject({ highlight: 'Lines', wordWrap: true });
  });

  it('shows the saved preferences again when saving fails', async () => {
    const { client, hook } = renderPreferences({
      'GET /api/settings': () => json({ preferences: defaults, recentRepositories: [] }),
      'PUT /api/settings/preferences': () => problem(500, 'settings-not-saved', 'The disk is full.'),
    });
    await waitFor(() => {
      expect(hook.result.current.preferences).toBeDefined();
    });

    act(() => {
      hook.result.current.update({ theme: 'Dark' });
    });
    expect(client.getQueryData<Settings>(queryKeys.settings)?.preferences).toEqual({
      ...defaults,
      theme: 'Dark',
    });

    await waitFor(() => {
      expect(client.isMutating()).toBe(0);
      expect(client.isFetching()).toBe(0);
      expect(hook.result.current.preferences).toEqual(defaults);
    });
  });

  it('keeps the last of quick changes even when the server is slower with an earlier one', async () => {
    let stored = defaults;
    const delays = [80, 0];
    const { client, hook, calls } = renderPreferences({
      'GET /api/settings': () => json({ preferences: stored, recentRepositories: [] }),
      'PUT /api/settings/preferences': async (request) => {
        const body = (await request.json()) as Preferences;
        await new Promise((resolve) => setTimeout(resolve, delays.shift() ?? 0));
        stored = body;
        return json(body);
      },
    });
    const { result } = hook;
    await waitFor(() => {
      expect(result.current.preferences).toBeDefined();
    });

    act(() => {
      result.current.update({ highlight: 'Characters' });
    });
    act(() => {
      result.current.update({ highlight: 'Lines' });
    });

    await waitFor(() => {
      expect(calls.filter((call) => call.startsWith('PUT'))).toHaveLength(2);
      expect(client.isMutating()).toBe(0);
      expect(client.isFetching()).toBe(0);
    });
    expect(stored).toMatchObject({ highlight: 'Lines' });
    expect(result.current.preferences).toMatchObject({ highlight: 'Lines' });
  });
});
