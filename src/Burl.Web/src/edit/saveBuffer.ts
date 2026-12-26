import { ApiError } from '../api/problem';
import { saveFile } from '../api/repositories';
import { isDirty, sameContent, type DiskVersion, type EditBuffers } from './editBuffers';

export type SaveOutcome = 'saved' | 'unchanged' | 'changed-on-disk';

/**
 * Saves the buffer of a working-tree file, after a save of it that is still running. A file that changed on disk is
 * not overwritten: the outcome says so and the next read of the file shows the user both versions.
 * @throws {ApiError} The host refused the save for another reason (unrepresentable characters, read-only file …).
 */
export function saveBuffer(store: EditBuffers, repoId: string, path: string): Promise<SaveOutcome> {
  return store.save(repoId, path, async () => {
    const buffer = store.get(repoId, path);
    if (buffer === undefined || !isDirty(buffer)) {
      return 'unchanged';
    }
    const hash = await write(repoId, path, buffer.base, buffer.text);
    if (hash === null) {
      return 'changed-on-disk';
    }
    store.saved(repoId, path, buffer.text, hash);
    return 'saved';
  });
}

/**
 * Writes the result of a merge over the version on disk it was merged with, and only then replaces the edit in the
 * buffer with it: a save that fails leaves the edit as it was.
 * @throws {ApiError} As {@link saveBuffer}.
 */
export function saveMerge(
  store: EditBuffers,
  repoId: string,
  path: string,
  disk: DiskVersion,
  text: string,
): Promise<SaveOutcome> {
  return store.save(repoId, path, async () => {
    if (sameContent(text, disk.text)) {
      store.replace(repoId, path, disk);
      return 'unchanged';
    }
    const hash = await write(repoId, path, disk, text);
    if (hash === null) {
      return 'changed-on-disk';
    }
    store.replace(repoId, path, { ...disk, text, hash }, performance.now());
    return 'saved';
  });
}

/** Replaces the version `base` of the file; returns the hash of what was written, or null when the file is newer. */
async function write(repoId: string, path: string, base: DiskVersion, text: string): Promise<string | null> {
  try {
    const result = await saveFile(repoId, path, {
      content: text,
      encoding: base.encoding,
      hasByteOrderMark: base.hasByteOrderMark,
      baseHash: base.hash,
    });
    return result.contentHash;
  } catch (error) {
    if (error instanceof ApiError && error.kind === 'file-changed-on-disk') {
      return null;
    }
    throw error;
  }
}
