/** What the file panel shows: the file's content, its annotation or the commits that changed it. */
export type FileTab = 'preview' | 'annotate' | 'history';

const tabs: readonly FileTab[] = ['preview', 'annotate', 'history'];

/**
 * State of the Files view in the URL: the revision of the tree (`?rev=`, HEAD when absent), the selected file
 * (`?path=`), the panel tab (`?tab=annotate` or `?tab=history`, the preview when absent), the line kept in view
 * (`?line=`) and the revision selected in the file's history (`?commit=`).
 */
export interface FilesLocation {
  rev: string | null;
  path: string | null;
  tab: FileTab;
  line: number | null;
  commit: string | null;
}

function nonEmpty(value: string | null): string | null {
  return value === null || value === '' ? null : value;
}

function lineOf(value: string | null): number | null {
  const line = Number(value);
  return value !== null && Number.isInteger(line) && line >= 1 ? line : null;
}

export function readFilesLocation(search: URLSearchParams): FilesLocation {
  return {
    rev: nonEmpty(search.get('rev')),
    path: nonEmpty(search.get('path')),
    tab: tabs.find((tab) => tab === search.get('tab')) ?? 'preview',
    line: lineOf(search.get('line')),
    commit: nonEmpty(search.get('commit')),
  };
}

/** `previous` with the Files parameters replaced by `location`; other parameters are kept. */
export function writeFilesLocation(previous: URLSearchParams, location: FilesLocation): URLSearchParams {
  const next = new URLSearchParams(previous);
  const values: [string, string | null][] = [
    ['rev', location.rev],
    ['path', location.path],
    ['tab', location.tab === 'preview' ? null : location.tab],
    ['line', location.line === null ? null : String(location.line)],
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
