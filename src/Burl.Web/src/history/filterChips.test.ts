import { describe, expect, it } from 'vitest';
import { datePresets, filterChips, isoDate, shortRef } from './filterChips';
import type { HistoryFilters } from './historyUrl';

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

describe('shortRef', () => {
  it('drops the namespace of full ref names and keeps expressions', () => {
    expect(shortRef('refs/heads/feature/x')).toBe('feature/x');
    expect(shortRef('refs/remotes/origin/main')).toBe('origin/main');
    expect(shortRef('refs/tags/v1.0')).toBe('v1.0');
    expect(shortRef('main..topic')).toBe('main..topic');
  });
});

describe('filterChips', () => {
  const filters: HistoryFilters = {
    refs: ['refs/heads/main', '^v1.0'],
    paths: ['src'],
    authors: ['alice@example.com', 'bob@example.com'],
    since: '2026-01-01',
    until: '2026-01-31',
    text: 'fix.*',
    regex: true,
    matchCase: true,
  };

  it('lists one chip per value in the order of the filter bar', () => {
    expect(filterChips(filters, 'alice@example.com').map((chip) => chip.label)).toEqual([
      'Branch: main',
      'Branch: ^v1.0',
      'User: me (alice@example.com)',
      'User: bob@example.com',
      'Since 2026-01-01',
      'Until 2026-01-31',
      'Path: src',
      'Text: /fix.*/ (match case)',
    ]);
    expect(filterChips(none, null)).toEqual([]);
  });

  it('removes only its own value', () => {
    const chips = filterChips(filters, null);
    const remove = (label: string) => chips.find((chip) => chip.label === label)?.remove(filters);

    expect(remove('Branch: main')?.refs).toEqual(['^v1.0']);
    expect(remove('User: bob@example.com')?.authors).toEqual(['alice@example.com']);
    expect(remove('Since 2026-01-01')).toEqual({ ...filters, since: null });
    expect(remove('Text: /fix.*/ (match case)')).toEqual({
      ...filters,
      text: '',
      regex: false,
      matchCase: false,
    });
  });
});

describe('date presets', () => {
  it('start the period on a whole local day', () => {
    const today = new Date(2026, 2, 31, 15, 30);
    expect(datePresets.map((preset) => `${preset.label}: ${isoDate(preset.since(today))}`)).toEqual([
      'Last 7 days: 2026-03-25',
      'Last 30 days: 2026-03-02',
      'Last 3 months: 2025-12-31',
      'Last year: 2025-03-31',
    ]);
  });
});
