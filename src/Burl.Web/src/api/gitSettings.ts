import { api } from './client';
import { ensureOk, unwrap } from './problem';
import type { components } from './schema';

export type EditableSettingName = components['schemas']['EditableSettingName'];
export type EditableSettingState = components['schemas']['EditableSettingState'];
export type ListedSetting = components['schemas']['ListedSetting'];
export type SettingChange = components['schemas']['SettingChange'];
export type SettingOrigin = components['schemas']['SettingOrigin'];
export type SettingsChanged = components['schemas']['SettingsChanged'];
export type SettingsOverview = components['schemas']['SettingsOverview'];
export type SettingValue = components['schemas']['SettingValue'];

/** The settings of git as they hold in a repository; without one, for all repositories of the user. */
export async function fetchGitSettings(
  repoId: string | null,
  signal: AbortSignal,
): Promise<SettingsOverview> {
  return repoId === null
    ? unwrap('GET /api/git-settings', await api.GET('/api/git-settings', { signal }))
    : unwrap(
        'GET /api/repos/{repoId}/git-settings',
        await api.GET('/api/repos/{repoId}/git-settings', { params: { path: { repoId } }, signal }),
      );
}

/** Changes settings, all of them or none. 409 `git-setting-not-changed` says why nothing was done. */
export async function changeGitSettings(
  repoId: string | null,
  changes: SettingChange[],
): Promise<SettingsChanged> {
  return repoId === null
    ? unwrap('POST /api/git-settings', await api.POST('/api/git-settings', { body: { changes } }))
    : unwrap(
        'POST /api/repos/{repoId}/git-settings',
        await api.POST('/api/repos/{repoId}/git-settings', {
          params: { path: { repoId } },
          body: { changes },
        }),
      );
}

/** Brings the config file from before a change back; 409 `git-settings-not-undone` when it has changed since. */
export async function undoGitSettings(repoId: string | null, id: string): Promise<void> {
  if (repoId === null) {
    ensureOk('POST /api/git-settings/undo', await api.POST('/api/git-settings/undo', { body: { id } }));
  } else {
    ensureOk(
      'POST /api/repos/{repoId}/git-settings/undo',
      await api.POST('/api/repos/{repoId}/git-settings/undo', {
        params: { path: { repoId } },
        body: { id },
      }),
    );
  }
}
