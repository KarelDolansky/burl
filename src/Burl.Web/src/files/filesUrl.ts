import type { FilesTarget } from '../api/appInfo';

/**
 * What the file panel shows: the file's content, its annotation, the commits that changed it or the commits that
 * changed a range of its lines.
 */
export type FileTab = 'preview' | 'annotate' | 'history' | 'lines';

const tabs: readonly FileTab[] = ['preview', 'annotate', 'history', 'lines'];

/**
 * State of the Files view in the URL: the revision of the tree (`?rev=`, HEAD when absent), the selected file
 * (`?path=`), the panel tab (`?tab=annotate`, `history` or `lines`; the preview when absent), the line kept in view
 * or the first line of the range whose history is shown (`?line=`), the last line of that range (`?end=`) and the
 * commit selected in a history (`?commit=`).
 */
export interface FilesLocation {
  rev: string | null;
  path: string | null;
  tab: FileTab;
  line: number | null;
  end: number | null;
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
    end: lineOf(search.get('end')),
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
    ['end', location.end === null ? null : String(location.end)],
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

/** The query string of the Files view for a `burl blame` or `burl log -L` target. */
export function filesTargetSearch(target: FilesTarget): string {
  const search = writeFilesLocation(new URLSearchParams(), {
    rev: target.revision,
    path: target.path,
    tab: target.panel === 'Annotate' ? 'annotate' : 'lines',
    line: target.line,
    end: target.endLine,
    commit: null,
  });
  return `?${search.toString()}`;
}

/** The directories that contain `path`, outermost first: `a/b/c.txt` gives `a` and `a/b`. */
export function parentDirectories(path: string): string[] {
  const segments = path.split('/').slice(0, -1);
  return segments.map((_, index) => segments.slice(0, index + 1).join('/'));
}
