import { api } from './client';
import { ensureOk, unwrap } from './problem';
import type { components } from './schema';

export type UpdateStatus = components['schemas']['UpdateStatus'];

export async function fetchUpdateStatus(): Promise<UpdateStatus> {
  return unwrap('GET /api/app/update', await api.GET('/api/app/update'));
}

/** Looks for a newer release now; answers with the state after the check. */
export async function checkForUpdates(): Promise<UpdateStatus> {
  return unwrap('POST /api/app/update/check', await api.POST('/api/app/update/check'));
}

/** Downloads the available release; the host then closes Burl, and the updater applies it and starts Burl again. */
export async function restartToUpdate(): Promise<void> {
  ensureOk('POST /api/app/update/restart', await api.POST('/api/app/update/restart'));
}
