import { api } from './client';
import { unwrap } from './problem';

/** Clones a repository into the new folder `name` of `parentDirectory`; aborting removes the unfinished clone. */
export async function cloneRepository(
  source: string,
  parentDirectory: string,
  name: string,
  operationId: string,
  signal: AbortSignal,
): Promise<string> {
  const created = unwrap(
    'POST /api/repos/clone',
    await api.POST('/api/repos/clone', { body: { source, parentDirectory, name, operationId }, signal }),
  );
  return created.path;
}

/** The progress stream of a clone. */
export function cloneProgressUrl(operationId: string): string {
  return `/api/repos/clone/${encodeURIComponent(operationId)}/progress`;
}

/** Makes a folder an empty repository; files in it stay. */
export async function initializeRepository(directory: string): Promise<string> {
  const created = unwrap('POST /api/repos/init', await api.POST('/api/repos/init', { body: { directory } }));
  return created.path;
}
