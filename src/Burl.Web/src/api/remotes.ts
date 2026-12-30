import { api } from './client';
import { ensureOk, unwrap } from './problem';
import type { components } from './schema';

export type RemoteInfo = components['schemas']['RemoteInfo'];
export type RemoteProgress = components['schemas']['RemoteProgress'];
export type PullMode = NonNullable<components['schemas']['PullMode']>;
export type PullResponse = components['schemas']['PullResponse'];
export type PushResult = components['schemas']['PushResult'];
export type PushPreview = components['schemas']['PushPreview'];

export async function listRemotes(repoId: string, signal: AbortSignal): Promise<RemoteInfo[]> {
  return unwrap(
    'GET /api/repos/{repoId}/remotes',
    await api.GET('/api/repos/{repoId}/remotes', { params: { path: { repoId } }, signal }),
  );
}

/** Fetches one remote, or all of them when `remote` is null. */
export async function fetchRemote(
  repoId: string,
  remote: string | null,
  operationId: string,
  signal: AbortSignal,
): Promise<void> {
  ensureOk(
    'POST /api/repos/{repoId}/fetch',
    await api.POST('/api/repos/{repoId}/fetch', {
      params: { path: { repoId } },
      body: { remote, operationId },
      signal,
    }),
  );
}

/** Pulls the upstream into the current branch; 409 `branch-changed` when that is not `branch` (null: any). */
export async function pull(
  repoId: string,
  branch: string | null,
  mode: PullMode,
  operationId: string,
  signal: AbortSignal,
): Promise<PullResponse> {
  return unwrap(
    'POST /api/repos/{repoId}/pull',
    await api.POST('/api/repos/{repoId}/pull', {
      params: { path: { repoId } },
      body: { branch, mode, operationId },
      signal,
    }),
  );
}

/** What a push of the current branch to `remote` would send, as far as the repository knows. */
export async function previewPush(
  repoId: string,
  branch: string,
  remote: string,
  signal: AbortSignal,
): Promise<PushPreview> {
  return unwrap(
    'GET /api/repos/{repoId}/push/preview',
    await api.GET('/api/repos/{repoId}/push/preview', {
      params: { path: { repoId }, query: { branch, remote } },
      signal,
    }),
  );
}

/**
 * Pushes the current branch to its upstream, or to `remote` (which becomes the upstream); 409 `branch-changed` when
 * the current branch is not `branch` (null: any), `branch-moved` when it is not at `commit` (null: any).
 */
export async function push(
  repoId: string,
  branch: string | null,
  remote: string | null,
  commit: string | null,
  forceWithLease: boolean,
  operationId: string,
  signal: AbortSignal,
): Promise<PushResult> {
  return unwrap(
    'POST /api/repos/{repoId}/push',
    await api.POST('/api/repos/{repoId}/push', {
      params: { path: { repoId } },
      body: { branch, remote, commit, forceWithLease, operationId },
      signal,
    }),
  );
}

/** The progress stream of a remote operation in a repository. */
export function operationProgressUrl(repoId: string, operationId: string): string {
  return `/api/repos/${encodeURIComponent(repoId)}/operations/${encodeURIComponent(operationId)}/progress`;
}

/**
 * Subscribes to the progress stream of an operation the caller is about to start. Resolves once the host has the
 * subscription (or after `readyTimeoutMs`, so a lost stream never blocks the operation); `close` ends it.
 */
export function subscribeProgress(
  url: string,
  onProgress: (progress: RemoteProgress) => void,
  readyTimeoutMs = 2000,
): { ready: Promise<void>; close: () => void } {
  const source = new EventSource(url);
  source.addEventListener('progress', (event) => {
    onProgress(JSON.parse((event as MessageEvent<string>).data) as RemoteProgress);
  });
  const ready = new Promise<void>((resolve) => {
    const timer = setTimeout(resolve, readyTimeoutMs);
    source.addEventListener('ready', () => {
      clearTimeout(timer);
      resolve();
    });
    source.addEventListener('error', () => {
      clearTimeout(timer);
      resolve();
    });
  });
  return {
    ready,
    close: () => {
      source.close();
    },
  };
}
