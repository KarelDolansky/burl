import { createContext, useContext } from 'react';
import type { RepositoryInfo } from '../api/repositories';

/** What Burl may do with the repository of the current tab. */
export interface RepositoryAccess {
  /** Burl may change the repository: it is on this computer (trust is asked when a write needs it). */
  writable: boolean;
  /** The files are on this computer, so an editor or the file manager can open them. */
  onThisComputer: boolean;
  /** The server (`[user@]host[:port]`) of a repository opened over SSH; null for a local one. */
  server: string | null;
  /** The location that opens another repository at an absolute path on the same computer or server. */
  locate: (path: string) => string;
}

const local: RepositoryAccess = {
  writable: true,
  onThisComputer: true,
  server: null,
  locate: (path) => path,
};

export const RepositoryAccessContext = createContext<RepositoryAccess>(local);

export function accessOf({ remote }: Pick<RepositoryInfo, 'remote'>): RepositoryAccess {
  if (remote === null) {
    return local;
  }
  return {
    writable: false,
    onThisComputer: false,
    server: remote,
    locate: (path) => `ssh://${remote}${path}`,
  };
}

/** The access of the current tab's repository; a local repository outside a tab. */
export function useRepositoryAccess(): RepositoryAccess {
  return useContext(RepositoryAccessContext);
}
