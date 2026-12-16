import { api } from './client';
import type { components } from './schema';

export type AppInfo = components['schemas']['AppInfoResponse'];

export async function fetchAppInfo(): Promise<AppInfo> {
  const { data, response } = await api.GET('/api/app/info');
  if (!response.ok || data === undefined) {
    throw new Error(`GET /api/app/info failed with HTTP ${String(response.status)}`);
  }
  return data;
}

/** Tells the host the UI rendered; `--smoke-test` waits for this. */
export async function reportReady(): Promise<void> {
  const { response } = await api.POST('/api/app/ready');
  if (!response.ok) {
    throw new Error(`POST /api/app/ready failed with HTTP ${String(response.status)}`);
  }
}
