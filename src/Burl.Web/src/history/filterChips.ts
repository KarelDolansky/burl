import type { HistoryFilters } from './historyUrl';

/** One active filter value, shown as a removable chip. */
export interface FilterChip {
  key: string;
  label: string;
  /** The filters without this value. */
  remove: (filters: HistoryFilters) => HistoryFilters;
}

const refPrefixes = ['refs/heads/', 'refs/remotes/', 'refs/tags/'];

/** A ref filter as the user knows it: full ref names without their namespace, expressions as typed. */
export function shortRef(ref: string): string {
  const prefix = refPrefixes.find((candidate) => ref.startsWith(candidate));
  return prefix === undefined ? ref : ref.slice(prefix.length);
}

export function filterChips(filters: HistoryFilters, me: string | null): FilterChip[] {
  const without = (key: 'refs' | 'paths' | 'authors', value: string) => (current: HistoryFilters) => ({
    ...current,
    [key]: current[key].filter((item) => item !== value),
  });
  return [
    ...filters.refs.map((ref) => ({
      key: `ref:${ref}`,
      label: `Branch: ${shortRef(ref)}`,
      remove: without('refs', ref),
    })),
    ...filters.authors.map((author) => ({
      key: `author:${author}`,
      label: `User: ${author === me ? `me (${author})` : author}`,
      remove: without('authors', author),
    })),
    ...(filters.since === null
      ? []
      : [
          {
            key: 'since',
            label: `Since ${filters.since}`,
            remove: (current: HistoryFilters) => ({ ...current, since: null }),
          },
        ]),
    ...(filters.until === null
      ? []
      : [
          {
            key: 'until',
            label: `Until ${filters.until}`,
            remove: (current: HistoryFilters) => ({ ...current, until: null }),
          },
        ]),
    ...filters.paths.map((path) => ({
      key: `path:${path}`,
      label: `Path: ${path}`,
      remove: without('paths', path),
    })),
    ...(filters.text === ''
      ? []
      : [
          {
            key: 'text',
            label: `Text: ${filters.regex ? `/${filters.text}/` : filters.text}${filters.matchCase ? ' (match case)' : ''}`,
            remove: (current: HistoryFilters) => ({ ...current, text: '', regex: false, matchCase: false }),
          },
        ]),
  ];
}

/** `yyyy-mm-dd` of a local date. */
export function isoDate(date: Date): string {
  const pad = (value: number) => String(value).padStart(2, '0');
  return `${String(date.getFullYear())}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}`;
}

/** The same day of an earlier month, or the last day of that month when it is shorter. */
function monthsBefore(today: Date, months: number): Date {
  const lastDay = new Date(today.getFullYear(), today.getMonth() - months + 1, 0).getDate();
  return new Date(today.getFullYear(), today.getMonth() - months, Math.min(today.getDate(), lastDay));
}

/** Date presets: the first day of the period ending today. */
export const datePresets: readonly { label: string; since: (today: Date) => Date }[] = [
  {
    label: 'Last 7 days',
    since: (today) => new Date(today.getFullYear(), today.getMonth(), today.getDate() - 6),
  },
  {
    label: 'Last 30 days',
    since: (today) => new Date(today.getFullYear(), today.getMonth(), today.getDate() - 29),
  },
  {
    label: 'Last 3 months',
    since: (today) => monthsBefore(today, 3),
  },
  {
    label: 'Last year',
    since: (today) => monthsBefore(today, 12),
  },
];
