import { ApiError } from '../api/problem';
import { saveFile } from '../api/repositories';
import { isDirty, type EditBuffers } from './editBuffers';

export type SaveOutcome = 'saved' | 'unchanged' | 'changed-on-disk';

/**
 * Saves the buffer of a working-tree file. A file that changed on disk is not overwritten: the outcome says so and
 * the next read of the file shows the user both versions.
 * @throws {ApiError} The host refused the save for another reason (unrepresentable characters, read-only file …).
 */
export async function saveBuffer(store: EditBuffers, repoId: string, path: string): Promise<SaveOutcome> {
  const buffer = store.get(repoId, path);
  if (buffer === undefined || !isDirty(buffer)) {
    return 'unchanged';
  }
  try {
    const result = await saveFile(repoId, path, {
      content: buffer.text,
      encoding: buffer.base.encoding,
      hasByteOrderMark: buffer.base.hasByteOrderMark,
      baseHash: buffer.base.hash,
    });
    store.saved(repoId, path, buffer.text, result.contentHash);
    return 'saved';
  } catch (error) {
    if (error instanceof ApiError && error.kind === 'file-changed-on-disk') {
      return 'changed-on-disk';
    }
    throw error;
  }
}
