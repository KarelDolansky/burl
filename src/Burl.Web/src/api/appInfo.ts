import { api } from './client';
import { ensureOk, unwrap } from './problem';
import type { components } from './schema';

export type AppInfo = components['schemas']['AppInfoResponse'];
export type LaunchRequest = components['schemas']['LaunchRequest'];
export type LaunchTarget = components['schemas']['LaunchTarget'];

export async function fetchAppInfo(): Promise<AppInfo> {
  return unwrap('GET /api/app/info', await api.GET('/api/app/info'));
}

/** Tells the host the UI rendered; `--smoke-test` waits for this. */
export async function reportReady(): Promise<void> {
  ensureOk('POST /api/app/ready', await api.POST('/api/app/ready'));
}

/** The repositories Burl was started for; the host forgets them once taken. */
export async function takeLaunchRequests(): Promise<LaunchRequest[]> {
  return unwrap('POST /api/app/launch-requests/take', await api.POST('/api/app/launch-requests/take'));
}

/** Shows the window's folder dialog; `null` when the user cancelled. */
export async function pickFolder(): Promise<string | null> {
  return unwrap('POST /api/app/pick-folder', await api.POST('/api/app/pick-folder')).path;
}

/** Server-sent events of the application: `ready`, then `launch-requested` for each forwarded launch. */
export const appEventsUrl = '/api/app/events';
