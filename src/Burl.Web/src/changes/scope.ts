import type { LaunchTarget } from '../api/appInfo';

/**
 * What the Changes view shows, from its URL (set by `burl diff`, plan 4.7): the usual groups or the working tree
 * against a revision, optionally limited to paths, with the staged changes selected first.
 */
export interface ChangesScope {
  staged: boolean;
  /** Full commit id the working tree is compared with; `null` for the usual groups. */
  rev: string | null;
  /** The revision as the user typed it. */
  label: string | null;
  paths: string[];
}

export function readScope(search: URLSearchParams): ChangesScope {
  const rev = search.get('rev');
  return {
    staged: search.get('staged') === '1',
    rev,
    label: rev === null ? null : (search.get('label') ?? rev.slice(0, 7)),
    paths: search.getAll('path'),
  };
}

export function isScoped(scope: ChangesScope): boolean {
  return scope.rev !== null || scope.paths.length > 0;
}

/** The query string of the Changes view for a launch target. */
export function targetSearch(target: LaunchTarget | null | undefined): string {
  const search = new URLSearchParams();
  if (target === null || target === undefined) {
    return '';
  }
  if (target.staged) {
    search.set('staged', '1');
  }
  if (target.revision !== null) {
    search.set('rev', target.revision);
    search.set('label', target.revisionLabel ?? target.revision.slice(0, 7));
  }
  for (const path of target.paths) {
    search.append('path', path);
  }
  const text = search.toString();
  return text === '' ? '' : `?${text}`;
}

/**
 * The query string that compares one file of the working tree with a revision and selects it: the file's path and,
 * for a rename, its old path, so the rename is detected.
 */
export function compareFileSearch(
  revision: { commit: string; label: string },
  path: string,
  originalPath: string | null,
): string {
  const search = new URLSearchParams({ rev: revision.commit, label: revision.label });
  search.append('path', path);
  if (originalPath !== null) {
    search.append('path', originalPath);
  }
  search.set('change', `revision:${path}`);
  return `?${search.toString()}`;
}

/** Whether a repository path lies within one of the limits (a file or a directory, or contains it). */
export function withinPaths(path: string, limits: readonly string[]): boolean {
  return (
    limits.length === 0 ||
    limits.some(
      (limit) =>
        path === limit ||
        path.startsWith(`${limit}/`) ||
        (path.endsWith('/') && `${limit}/`.startsWith(path)),
    )
  );
}
