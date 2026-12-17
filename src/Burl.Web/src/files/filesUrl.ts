/** What the file panel shows: the file's content or the commits that changed it. */
export type FileTab = 'preview' | 'history';

/**
 * State of the Files view in the URL: the revision of the tree (`?rev=`, HEAD when absent), the selected file
 * (`?path=`), the panel tab (`?tab=history`, the preview when absent) and the revision selected in the file's
 * history (`?commit=`).
 */
export interface FilesLocation {
  rev: string | null;
  path: string | null;
  tab: FileTab;
  commit: string | null;
}

function nonEmpty(value: string | null): string | null {
  return value === null || value === '' ? null : value;
}

export function readFilesLocation(search: URLSearchParams): FilesLocation {
  return {
    rev: nonEmpty(search.get('rev')),
    path: nonEmpty(search.get('path')),
    tab: search.get('tab') === 'history' ? 'history' : 'preview',
    commit: nonEmpty(search.get('commit')),
  };
}

/** `previous` with the Files parameters replaced by `location`; other parameters are kept. */
export function writeFilesLocation(previous: URLSearchParams, location: FilesLocation): URLSearchParams {
  const next = new URLSearchParams(previous);
  const values: [string, string | null][] = [
    ['rev', location.rev],
    ['path', location.path],
    ['tab', location.tab === 'history' ? 'history' : null],
    ['commit', location.commit],
  ];
  for (const [name, value] of values) {
    if (value === null) {
      next.delete(name);
    } else {
      next.set(name, value);
    }
  }
  return next;
}

/** The directories that contain `path`, outermost first: `a/b/c.txt` gives `a` and `a/b`. */
export function parentDirectories(path: string): string[] {
  const segments = path.split('/').slice(0, -1);
  return segments.map((_, index) => segments.slice(0, index + 1).join('/'));
}
