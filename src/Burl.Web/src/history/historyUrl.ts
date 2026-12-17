import type { HistoryTarget } from '../api/appInfo';
import type { LogQuery } from '../api/history';

/** The filters of the history view, kept in the URL so that `burl log` and the tab session can open them. */
export interface HistoryFilters {
  /** Revisions and ranges (`main`, `^v1.0`, `a..b`); empty means all refs. */
  refs: string[];
  paths: string[];
  /** Author e-mails. */
  authors: string[];
  /** ISO dates (`yyyy-mm-dd`), inclusive. */
  since: string | null;
  until: string | null;
  text: string;
  regex: boolean;
  matchCase: boolean;
}

export function readFilters(search: URLSearchParams): HistoryFilters {
  return {
    refs: search.getAll('ref'),
    paths: search.getAll('path'),
    authors: search.getAll('author'),
    since: search.get('since'),
    until: search.get('until'),
    text: search.get('text') ?? '',
    regex: search.get('regex') === '1',
    matchCase: search.get('case') === '1',
  };
}

/** Replaces the filters in `search`, keeping its other parameters. */
export function writeFilters(search: URLSearchParams, filters: HistoryFilters): URLSearchParams {
  const next = new URLSearchParams(search);
  for (const key of ['ref', 'path', 'author', 'since', 'until', 'text', 'regex', 'case']) {
    next.delete(key);
  }
  filters.refs.forEach((ref) => {
    next.append('ref', ref);
  });
  filters.paths.forEach((path) => {
    next.append('path', path);
  });
  filters.authors.forEach((author) => {
    next.append('author', author);
  });
  if (filters.since !== null) {
    next.set('since', filters.since);
  }
  if (filters.until !== null) {
    next.set('until', filters.until);
  }
  if (filters.text !== '') {
    next.set('text', filters.text);
    if (filters.regex) {
      next.set('regex', '1');
    }
    if (filters.matchCase) {
      next.set('case', '1');
    }
  }
  return next;
}

/** The query string of the History view for a `burl log` or `burl show` target. */
export function historyTargetSearch(target: HistoryTarget): string {
  const search = writeFilters(new URLSearchParams(), {
    ...readFilters(new URLSearchParams()),
    refs: target.revisions,
    paths: target.paths,
  });
  if (target.commit !== null) {
    search.set('commit', target.commit);
  }
  const text = search.toString();
  return text === '' ? '' : `?${text}`;
}

/**
 * The `/log` query of the filters. Dates are whole local days: `since` from the start of its day, `until` to the
 * end of its day.
 */
export function logQuery(filters: HistoryFilters): LogQuery {
  const query: LogQuery = filters.refs.length === 0 ? { all: true } : { ref: filters.refs };
  if (filters.paths.length > 0) {
    query.path = filters.paths;
  }
  if (filters.authors.length > 0) {
    query.author = filters.authors;
  }
  if (filters.since !== null) {
    query.since = localDay(filters.since, 0).toISOString();
  }
  if (filters.until !== null) {
    query.until = new Date(localDay(filters.until, 1).getTime() - 1).toISOString();
  }
  if (filters.text !== '') {
    query.text = filters.text;
    query.regex = filters.regex;
    query.matchCase = filters.matchCase;
  }
  return query;
}

function localDay(isoDate: string, addDays: number): Date {
  const [year, month, day] = isoDate.split('-').map(Number);
  return new Date(year ?? 1970, (month ?? 1) - 1, (day ?? 1) + addDays);
}
