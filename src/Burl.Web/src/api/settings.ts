import { api } from './client';
import { unwrap } from './problem';
import type { components } from './schema';

export type Settings = components['schemas']['SettingsResponse'];
export type Preferences = components['schemas']['Preferences'];
export type ThemePreference = components['schemas']['ThemePreference'];
export type RecentRepository = components['schemas']['RecentRepository'];

export async function fetchSettings(): Promise<Settings> {
  return unwrap('GET /api/settings', await api.GET('/api/settings'));
}

export async function savePreferences(preferences: Preferences): Promise<Preferences> {
  return unwrap(
    'PUT /api/settings/preferences',
    await api.PUT('/api/settings/preferences', { body: preferences }),
  );
}

export async function removeRecentRepository(path: string): Promise<Settings> {
  return unwrap(
    'DELETE /api/settings/recent',
    await api.DELETE('/api/settings/recent', { params: { query: { path } } }),
  );
}
