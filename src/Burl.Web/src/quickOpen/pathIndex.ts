/** A path that matches a quick-open query, with the indices of its matched characters. */
export interface PathMatch {
  path: string;
  positions: number[];
}

/** The best matches of a query, best first, and how many paths match in all. */
export interface PathSearchResult {
  query: string;
  total: number;
  matches: PathMatch[];
}

/** How many matches quick-open shows. */
export const quickOpenLimit = 100;

const boundaryBonus = 8;
const consecutiveBonus = 4;
const maxGapPenalty = 6;
const fileNameBonus = 20;
const exactFileNameBonus = 20;

const slash = 0x2f;
const dot = 0x2e;

function isSeparator(code: number): boolean {
  return code === slash || code === 0x5c || code === 0x5f || code === 0x2d || code === dot || code === 0x20;
}

function isLower(code: number): boolean {
  return code >= 0x61 && code <= 0x7a;
}

function isUpper(code: number): boolean {
  return code >= 0x41 && code <= 0x5a;
}

/** Whether the character at `index` starts a word: after a separator, at a camel-case hump or at `start`. */
function startsWord(path: string, index: number, start: number): boolean {
  if (index === start) {
    return true;
  }
  const previous = path.charCodeAt(index - 1);
  return isSeparator(previous) || (isLower(previous) && isUpper(path.charCodeAt(index)));
}

/** Lower case with the same length, so match positions in it are positions in `text`. */
export function foldCase(text: string): string {
  const lower = text.toLowerCase();
  if (lower.length === text.length) {
    return lower;
  }
  let folded = '';
  for (const char of text) {
    const lowerChar = char.toLowerCase();
    folded += lowerChar.length === char.length ? lowerChar : char;
  }
  return folded;
}

/** The query as it is matched: case folded, without whitespace, with `/` as the only directory separator. */
export function normalizeQuery(query: string): string {
  return foldCase(query.replace(/\s+/g, '').replaceAll('\\', '/'));
}

/**
 * Scores the tightest occurrence of `query` as a subsequence of `folded` from `start` that ends where the earliest
 * occurrence ends, and writes its positions to `positions`. Returns `null` when there is none.
 */
function scoreFrom(
  query: string,
  path: string,
  folded: string,
  start: number,
  positions: Int32Array,
): number | null {
  let end = start;
  for (let k = 0; k < query.length; k++) {
    const found = folded.indexOf(query.charAt(k), end);
    if (found < 0) {
      return null;
    }
    end = found + 1;
  }
  let index = end - 1;
  let score = 0;
  let next = -1;
  for (let k = query.length - 1; k >= 0; k--) {
    const code = query.charCodeAt(k);
    while (folded.charCodeAt(index) !== code) {
      index--;
    }
    positions[k] = index;
    score += startsWord(path, index, start) ? 1 + boundaryBonus : 1;
    if (next >= 0) {
      const gap = next - index - 1;
      score += gap === 0 ? consecutiveBonus : -Math.min(gap, maxGapPenalty);
    }
    next = index;
    index--;
  }
  return score;
}

/** Whether the file name from `nameStart` is the query, or the query and one extension. */
function isExactFileName(query: string, folded: string, nameStart: number): boolean {
  const end = nameStart + query.length;
  return (
    folded.startsWith(query, nameStart) &&
    (end === folded.length || (folded.charCodeAt(end) === dot && folded.indexOf('.', end + 1) < 0))
  );
}

interface Ranked {
  index: number;
  score: number;
  positions: Int32Array;
}

/**
 * Whether the path at `index` with `score` ranks before `b`: higher score, then the shorter path, then the path in
 * ordinal order.
 */
function ranksBefore(score: number, index: number, b: Ranked, paths: readonly string[]): boolean {
  if (score !== b.score) {
    return score > b.score;
  }
  const pathA = paths[index] ?? '';
  const pathB = paths[b.index] ?? '';
  return pathA.length !== pathB.length ? pathA.length < pathB.length : pathA < pathB;
}

/**
 * The tracked paths of a repository and fuzzy search over them for quick-open. A query matches a path that contains
 * its characters in order. Matches in the file name, at word starts and in runs rank higher. A query that continues
 * the previous one searches only the previous matches.
 */
export class PathIndex {
  private paths: readonly string[] = [];
  private folded: string[] = [];
  private nameStarts = new Int32Array(0);
  private previousQuery = '';
  private previousMatches: Int32Array | null = null;

  get size(): number {
    return this.paths.length;
  }

  replace(paths: readonly string[]): void {
    this.paths = paths;
    this.folded = paths.map(foldCase);
    this.nameStarts = Int32Array.from(paths, (path) => path.lastIndexOf('/') + 1);
    this.previousQuery = '';
    this.previousMatches = null;
  }

  search(query: string, limit: number): PathSearchResult {
    const normalized = normalizeQuery(query);
    if (normalized === '') {
      this.previousQuery = '';
      this.previousMatches = null;
      return {
        query,
        total: this.paths.length,
        matches: this.paths.slice(0, limit).map((path) => ({ path, positions: [] })),
      };
    }

    const candidates =
      this.previousMatches !== null && normalized.startsWith(this.previousQuery)
        ? this.previousMatches
        : null;
    const count = candidates === null ? this.paths.length : candidates.length;
    const matched = new Int32Array(count);
    let total = 0;
    const best: Ranked[] = [];
    const scratch = new Int32Array(normalized.length);
    const inFileNameOnly = !normalized.includes('/');

    for (let n = 0; n < count; n++) {
      const index = candidates === null ? n : (candidates[n] ?? 0);
      const path = this.paths[index] ?? '';
      const folded = this.folded[index] ?? '';
      let score: number | null;
      if (inFileNameOnly) {
        const nameStart = this.nameStarts[index] ?? 0;
        score = scoreFrom(normalized, path, folded, nameStart, scratch);
        if (score !== null) {
          score += isExactFileName(normalized, folded, nameStart)
            ? fileNameBonus + exactFileNameBonus
            : fileNameBonus;
        } else if (nameStart > 0) {
          score = scoreFrom(normalized, path, folded, 0, scratch);
        }
      } else {
        score = scoreFrom(normalized, path, folded, 0, scratch);
      }
      if (score === null) {
        continue;
      }
      matched[total++] = index;
      const worst = best.at(-1);
      if (best.length < limit || (worst !== undefined && ranksBefore(score, index, worst, this.paths))) {
        let at = best.length;
        while (at > 0 && ranksBefore(score, index, best[at - 1] as Ranked, this.paths)) {
          at--;
        }
        best.splice(at, 0, { index, score, positions: scratch.slice() });
        if (best.length > limit) {
          best.pop();
        }
      }
    }

    this.previousQuery = normalized;
    this.previousMatches = matched.slice(0, total);
    return {
      query,
      total,
      matches: best.map((ranked) => ({
        path: this.paths[ranked.index] ?? '',
        positions: Array.from(ranked.positions),
      })),
    };
  }
}
