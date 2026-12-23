import { api } from './client';
import { unwrap } from './problem';
import type { components } from './schema';

/**
 * The host always writes every preference (missing ones get their defaults); the schema marks them optional only
 * because a request may omit them.
 */
export type Preferences = Required<components['schemas']['Preferences']>;
export type Settings = Omit<components['schemas']['SettingsResponse'], 'preferences'> & {
  preferences: Preferences;
};
export type ThemePreference = components['schemas']['ThemePreference'];
export type DarkTheme = components['schemas']['DarkTheme'];
export type ContrastPreference = components['schemas']['ContrastPreference'];
export type AccentColor = components['schemas']['AccentColor'];
export type Density = components['schemas']['Density'];
export type DiffLayout = components['schemas']['DiffLayout'];
export type IntralineHighlight = components['schemas']['IntralineHighlight'];
export type WhitespaceMode = components['schemas']['WhitespaceMode'];
export type ChangeListLayout = components['schemas']['ChangeListLayout'];
export type RecentRepository = components['schemas']['RecentRepository'];
export type KeyboardShortcuts = components['schemas']['KeyboardShortcuts'];

function complete<T extends { preferences: components['schemas']['Preferences'] }>(
  value: T,
): Omit<T, 'preferences'> & { preferences: Preferences } {
  return { ...value, preferences: value.preferences as Preferences };
}

export async function fetchSettings(): Promise<Settings> {
  return complete(unwrap('GET /api/settings', await api.GET('/api/settings')));
}

export async function savePreferences(preferences: Preferences): Promise<Preferences> {
  return unwrap(
    'PUT /api/settings/preferences',
    await api.PUT('/api/settings/preferences', { body: preferences }),
  ) as Preferences;
}

export async function saveKeyboardShortcuts(
  overrides: KeyboardShortcuts['overrides'],
): Promise<KeyboardShortcuts> {
  return unwrap(
    'PUT /api/settings/keyboard-shortcuts',
    await api.PUT('/api/settings/keyboard-shortcuts', { body: { overrides } }),
  );
}

export async function removeRecentRepository(path: string): Promise<Settings> {
  return complete(
    unwrap(
      'DELETE /api/settings/recent',
      await api.DELETE('/api/settings/recent', { params: { query: { path } } }),
    ),
  );
}

export async function saveRepository(location: string): Promise<Settings> {
  return complete(
    unwrap('PUT /api/settings/saved', await api.PUT('/api/settings/saved', { body: { location } })),
  );
}

export async function removeSavedRepository(location: string): Promise<Settings> {
  return complete(
    unwrap(
      'DELETE /api/settings/saved',
      await api.DELETE('/api/settings/saved', { params: { query: { location } } }),
    ),
  );
}
