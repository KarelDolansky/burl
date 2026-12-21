import type { CompareMode } from '../api/branches';

/** Two revisions compared and how (`?a=&b=&mode=two-dot|three-dot`, three-dot when absent). */
export interface CompareTarget {
  a: string | null;
  b: string | null;
  mode: CompareMode;
}

/** What the Compare view shows beside the comparison: its files or its commits (`?tab=commits`). */
export type CompareTab = 'files' | 'commits';

const modeNames: Record<CompareMode, string> = { TwoDot: 'two-dot', ThreeDot: 'three-dot' };

export function readCompare(search: URLSearchParams): CompareTarget {
  const value = (name: string) => {
    const text = search.get(name)?.trim() ?? '';
    return text === '' ? null : text;
  };
  return {
    a: value('a'),
    b: value('b'),
    mode: search.get('mode') === modeNames.TwoDot ? 'TwoDot' : 'ThreeDot',
  };
}

/** The search of a Compare view URL for `target`. */
export function compareSearch(target: CompareTarget): URLSearchParams {
  const search = new URLSearchParams();
  if (target.a !== null) {
    search.set('a', target.a);
  }
  if (target.b !== null) {
    search.set('b', target.b);
  }
  search.set('mode', modeNames[target.mode]);
  return search;
}

/**
 * The commits whose changes make up the compared files: three-dot compares from the merge base, so the commits of `b`
 * since it forked (`a..b`); two-dot compares the two commits, so the commits of either side since the fork (`a...b`).
 */
export function commitRange(a: string, b: string, mode: CompareMode): string {
  return mode === 'ThreeDot' ? `${a}..${b}` : `${a}...${b}`;
}
