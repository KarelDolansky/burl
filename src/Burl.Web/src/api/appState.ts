import { api } from './client';
import { ensureOk, unwrap } from './problem';
import type { components } from './schema';

export type RestoredTabs = components['schemas']['RestoredTabs'];
export type SkippedTab = components['schemas']['SkippedTab'];
export type PreviousTabs = components['schemas']['PreviousTabsResponse'];
export type SavedTabs = components['schemas']['TabsResponse'];
export type TabEntry = components['schemas']['TabEntry'];
export type TabGroupEntry = components['schemas']['TabGroupEntry'];

/** The tabs open when the last session ended, until they are restored. */
export async function fetchPreviousTabs(): Promise<PreviousTabs> {
  return unwrap('GET /api/app-state/previous-tabs', await api.GET('/api/app-state/previous-tabs'));
}

/** Opens the last session's tabs again. */
export async function restorePreviousTabs(): Promise<RestoredTabs> {
  return unwrap(
    'POST /api/app-state/previous-tabs/restore',
    await api.POST('/api/app-state/previous-tabs/restore'),
  );
}

/**
 * Opens the last session's tabs again if this is the start of the run and the launch opened no repository. Tabs whose
 * server or drive may take long to answer are only counted (`waiting`); {@link restorePreviousTabs} opens them.
 */
export async function restorePreviousTabsAtStartup(): Promise<RestoredTabs> {
  return unwrap(
    'POST /api/app-state/previous-tabs/restore-at-startup',
    await api.POST('/api/app-state/previous-tabs/restore-at-startup'),
  );
}

/** Forgets the last session's tabs that were not opened again. */
export async function forgetPreviousTabs(): Promise<void> {
  ensureOk('DELETE /api/app-state/previous-tabs', await api.DELETE('/api/app-state/previous-tabs'));
}

/** The open tabs and their groups as they were saved last in this run; none at its start. */
export async function fetchTabs(): Promise<SavedTabs> {
  return unwrap('GET /api/app-state/tabs', await api.GET('/api/app-state/tabs'));
}

/** Saves the open tabs, in the order shown, and their groups for the next start. */
export async function saveTabs(
  tabs: TabEntry[],
  activeRepoId: string | null,
  groups: TabGroupEntry[],
): Promise<void> {
  ensureOk(
    'PUT /api/app-state/tabs',
    await api.PUT('/api/app-state/tabs', { body: { tabs, activeRepoId, groups } }),
  );
}
