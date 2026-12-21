import { describe, expect, it } from 'vitest';
import { foldCase, normalizeQuery, PathIndex } from './pathIndex';

function indexOf(paths: string[]): PathIndex {
  const index = new PathIndex();
  index.replace(paths);
  return index;
}

function found(index: PathIndex, query: string, limit = 10): string[] {
  return index.search(query, limit).matches.map((match) => match.path);
}

describe('PathIndex', () => {
  it('matches paths that contain the query characters in order, ignoring case', () => {
    const index = indexOf(['src/App.tsx', 'docs/readme.md', 'src/api/client.ts']);

    expect(found(index, 'APC').sort()).toEqual(['src/api/client.ts']);
    expect(found(index, 'xyz')).toEqual([]);
  });

  it('ranks a match in the file name above one spread over directories', () => {
    const index = indexOf(['button/styles/index.css', 'src/ui/Button.tsx']);

    expect(found(index, 'button')).toEqual(['src/ui/Button.tsx', 'button/styles/index.css']);
  });

  it('ranks the exact file name first, then word starts, then the shorter path', () => {
    const index = indexOf(['src/a/bigtable.ts', 'src/a/b/TableView.tsx', 'src/table.ts', 'src/tables/x.ts']);

    expect(found(index, 'table')[0]).toBe('src/table.ts');
    expect(found(index, 'table').indexOf('src/a/b/TableView.tsx')).toBeLessThan(
      found(index, 'table').indexOf('src/a/bigtable.ts'),
    );
  });

  it('matches across directories when the query has a slash', () => {
    const index = indexOf(['web/src/main.ts', 'host/src/main.cs', 'web/main.ts']);

    expect(found(index, 'web/src/main').sort()).toEqual(['web/src/main.ts']);
    expect(found(index, 'host\\main')).toEqual(['host/src/main.cs']);
  });

  it('returns the positions of the matched characters, in the file name when it matches there', () => {
    const index = indexOf(['src/ui/Button.tsx']);

    expect(index.search('btn', 1).matches[0]?.positions).toEqual([7, 10, 12]);
    expect(index.search('s/b', 1).matches[0]?.positions).toEqual([0, 6, 7]);
  });

  it('counts all matches and returns at most the limit', () => {
    const paths = Array.from({ length: 30 }, (_, n) => `dir/file${String(n)}.txt`);
    const index = indexOf(paths);

    const result = index.search('file', 5);

    expect(result.total).toBe(30);
    expect(result.matches).toHaveLength(5);
  });

  it('lists the first paths in index order for an empty query', () => {
    const index = indexOf(['a.txt', 'b.txt', 'c.txt']);

    expect(index.search('  ', 2)).toEqual({
      query: '  ',
      total: 3,
      matches: [
        { path: 'a.txt', positions: [] },
        { path: 'b.txt', positions: [] },
      ],
    });
  });

  it('gives the same results when a query continues the previous one or starts over', () => {
    const paths = ['src/app/main.ts', 'src/apply.ts', 'tests/main.test.ts', 'map.json'];
    const incremental = indexOf(paths);
    incremental.search('ma', 10);
    incremental.search('mai', 10);
    const fresh = indexOf(paths);

    expect(incremental.search('main', 10)).toEqual(fresh.search('main', 10));
    expect(incremental.search('ap', 10)).toEqual(fresh.search('ap', 10));
  });

  it('searches the new paths after they are replaced', () => {
    const index = indexOf(['old.txt']);
    index.search('n', 10);

    index.replace(['new.txt', 'other.txt', 'renamed.txt']);

    expect(found(index, 'ne')).toEqual(['new.txt', 'renamed.txt']);
    expect(index.size).toBe(3);
  });
});

describe('normalizeQuery', () => {
  it('drops whitespace, folds case and uses / as the separator', () => {
    expect(normalizeQuery(' Src\\Main Ts ')).toBe('src/maints');
  });
});

describe('foldCase', () => {
  it('keeps the length of the text, so positions stay valid', () => {
    const text = 'İstanbul/Ärger.md';

    expect(foldCase(text)).toHaveLength(text.length);
    expect(foldCase(text)).toBe('İstanbul/ärger.md');
  });
});
