import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { Preferences } from '../api/settings';
import { json, mockApi } from '../test/mockApi';
import { defaultPreferences } from '../test/preferences';
import { WindowSettings } from './WindowSettings';

function renderSettings(isOnWayland: boolean) {
  const saved: Preferences[] = [];
  const calls = mockApi({
    'GET /api/app/info': () => json({ version: '1.2.3', canPickFolder: true, isOnWayland }),
    'GET /api/settings': () =>
      json({
        preferences: defaultPreferences,
        recentRepositories: [],
        editor: {},
        keyboardShortcuts: { overrides: {} },
        savedRepositories: [],
      }),
    'PUT /api/settings/preferences': async (request) => {
      const body = (await request.json()) as Preferences;
      saved.push(body);
      return json(body);
    },
  });
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <WindowSettings />
    </QueryClientProvider>,
  );
  return { calls, saved };
}

describe('WindowSettings', () => {
  afterEach(() => {
    cleanup();
    vi.unstubAllGlobals();
  });

  it('offers to remember the monitor on Wayland', async () => {
    const { saved } = renderSettings(true);

    fireEvent.click(await screen.findByLabelText('Remember the monitor'));

    await waitFor(() => {
      expect(saved.at(-1)?.rememberMonitor).toBe(true);
    });
  });

  it('shows nothing where the window always comes back to its monitor', async () => {
    const { calls } = renderSettings(false);

    await waitFor(() => {
      expect(calls).toContain('GET /api/app/info');
    });
    expect(screen.queryByLabelText('Remember the monitor')).toBeNull();
  });
});
