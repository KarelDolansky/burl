import { api } from './client';
import { ensureOk, unwrap } from './problem';
import type { components } from './schema';

export type AppInfo = components['schemas']['AppInfoResponse'];
export type DamagedFile = components['schemas']['DamagedFile'];
export type LaunchRequest = components['schemas']['LaunchRequest'];
export type LaunchTarget = components['schemas']['LaunchTarget'];
export type HistoryTarget = components['schemas']['HistoryTarget'];
export type FilesTarget = components['schemas']['FilesTarget'];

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

/** Files of the user's configuration that were damaged and replaced by the defaults in this session. */
export async function fetchDamagedFiles(): Promise<DamagedFile[]> {
  return unwrap('GET /api/app/damaged-files', await api.GET('/api/app/damaged-files'));
}

export async function dismissDamagedFiles(): Promise<void> {
  ensureOk('DELETE /api/app/damaged-files', await api.DELETE('/api/app/damaged-files'));
}

/** While the UI reports unsaved edits, closing the window sends `close-requested` instead of closing it. */
export async function reportUnsavedChanges(hasUnsavedChanges: boolean): Promise<void> {
  ensureOk(
    'PUT /api/app/unsaved-changes',
    await api.PUT('/api/app/unsaved-changes', { body: { hasUnsavedChanges } }),
  );
}

/** Closes the window without asking again, after the user decided about unsaved edits. */
export async function closeWindow(): Promise<void> {
  ensureOk('POST /api/app/close', await api.POST('/api/app/close'));
}

/**
 * Server-sent events of the application: `ready`, then `launch-requested` for each forwarded launch,
 * `close-requested` when the window is closed with unsaved edits, `update-changed` when the update status changed and
 * `damaged-files-changed` when a damaged file was found or the list was dismissed.
 */
export const appEventsUrl = '/api/app/events';

let events: EventSource | null = null;
let listeners = 0;

/**
 * Listens to one event of the application's stream. All listeners share one connection, which closes with the last
 * of them.
 */
export function subscribeAppEvent(name: string, listener: () => void): () => void {
  events ??= new EventSource(appEventsUrl);
  const source = events;
  listeners += 1;
  source.addEventListener(name, listener);
  return () => {
    source.removeEventListener(name, listener);
    listeners -= 1;
    if (listeners === 0) {
      source.close();
      events = null;
    }
  };
}
