import { describe, expect, it } from 'vitest';
import { historyTargetSearch, logQuery, readFilters, writeFilters, type HistoryFilters } from './historyUrl';

const none: HistoryFilters = {
  refs: [],
  paths: [],
  authors: [],
  since: null,
  until: null,
  text: '',
  regex: false,
  matchCase: false,
};

describe('history filters in the URL', () => {
  it('round-trips every filter and keeps the other parameters', () => {
    const filters: HistoryFilters = {
      refs: ['main', '^v1.0'],
      paths: ['src', 'docs/a b.md'],
      authors: ['alice@example.com'],
      since: '2026-01-05',
      until: '2026-02-01',
      text: 'fix(.*)',
      regex: true,
      matchCase: true,
    };

    const search = writeFilters(new URLSearchParams('commit=abc&ref=old'), filters);

    expect(readFilters(search)).toEqual(filters);
    expect(search.get('commit')).toBe('abc');
  });

  it('leaves out empty filters and text options without text', () => {
    const search = writeFilters(new URLSearchParams(), { ...none, regex: true, matchCase: true });

    expect(search.toString()).toBe('');
  });
});

describe('logQuery', () => {
  it('lists all refs without a revision', () => {
    expect(logQuery(none)).toEqual({ all: true });
  });

  it('passes the filters and covers whole local days', () => {
    const query = logQuery({
      ...none,
      refs: ['main'],
      paths: ['src'],
      authors: ['bob@example.com'],
      since: '2026-01-05',
      until: '2026-01-05',
      text: 'retry',
    });

    expect(query).toEqual({
      ref: ['main'],
      path: ['src'],
      author: ['bob@example.com'],
      since: new Date(2026, 0, 5).toISOString(),
      until: new Date(new Date(2026, 0, 6).getTime() - 1).toISOString(),
      text: 'retry',
      regex: false,
      matchCase: false,
    });
  });
});

describe('historyTargetSearch', () => {
  it('lists the revisions and paths of burl log', () => {
    const search = historyTargetSearch({
      revisions: ['main..topic', '^v1.0'],
      paths: ['src', 'README.md'],
      commit: null,
    });

    expect(search).toBe('?ref=main..topic&ref=%5Ev1.0&path=src&path=README.md');
    expect(readFilters(new URLSearchParams(search))).toEqual({
      ...none,
      refs: ['main..topic', '^v1.0'],
      paths: ['src', 'README.md'],
    });
  });

  it('selects the commit of burl show', () => {
    const commit = 'a'.repeat(40);

    expect(historyTargetSearch({ revisions: [commit], paths: [], commit })).toBe(
      `?ref=${commit}&commit=${commit}`,
    );
  });
});
