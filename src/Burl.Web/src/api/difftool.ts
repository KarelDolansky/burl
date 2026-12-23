import { api } from './client';
import { ensureOk, unwrap } from './problem';
import type { WhitespaceMode } from './repositories';
import type { components } from './schema';

export type DifftoolFiles = components['schemas']['DifftoolResponse'];

/** Reads and compares the two files of `burl difftool`. */
export async function fetchDifftoolFiles(
  whitespace: WhitespaceMode,
  full: boolean,
  encoding: string | null,
): Promise<DifftoolFiles> {
  return unwrap(
    'GET /api/difftool',
    await api.GET('/api/difftool', {
      params: { query: { whitespace, full, ...(encoding === null ? {} : { encoding }) } },
    }),
  );
}

/** Ends `burl difftool`, so git goes on with the next file. */
export async function closeDifftool(): Promise<void> {
  ensureOk('POST /api/difftool/close', await api.POST('/api/difftool/close'));
}
