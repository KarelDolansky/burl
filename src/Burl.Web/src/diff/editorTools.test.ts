import { describe, expect, it } from 'vitest';
import { sideDecorations, unifiedDecorations } from './editorTools';
import type { Hunk } from './hunks';
import { partsOfPairs } from './intraline';
import { buildUnified } from './unified';

const oldLines = ['one 1', 'two 1', 'same', 'gone', 'three 1'];
const newLines = ['one 2', 'two 2', 'more', 'same', 'three 2'];
const hunks: Hunk[] = [
  { oldStart: 1, oldCount: 2, newStart: 1, newCount: 3 },
  { oldStart: 4, oldCount: 1, newStart: 4, newCount: 0 },
  { oldStart: 5, oldCount: 1, newStart: 5, newCount: 1 },
];
const partsOf = partsOfPairs(oldLines, newLines, 'words');

type Decorations = ReturnType<typeof sideDecorations>['lines'];
const lineRanges = (decorations: Decorations) =>
  decorations.map(({ range, options }) => [range.startLineNumber, range.endLineNumber, options.className]);
const parts = (decorations: Decorations) =>
  decorations.map(({ range, options }) => [
    range.startLineNumber,
    range.startColumn,
    range.endColumn,
    options.inlineClassName,
  ]);

describe('sideDecorations', () => {
  it('marks the changed lines of each side', () => {
    expect(lineRanges(sideDecorations('old', hunks, partsOf, 'words').lines)).toEqual([
      [1, 2, 'burl-line-modified'],
      [4, 4, 'burl-line-deleted'],
      [5, 5, 'burl-line-modified'],
    ]);
    expect(lineRanges(sideDecorations('new', hunks, partsOf, 'words').lines)).toEqual([
      [1, 3, 'burl-line-modified'],
      [5, 5, 'burl-line-modified'],
    ]);
  });

  it('finds the changed parts only of the paired lines asked for', () => {
    const { partsWithin } = sideDecorations('new', hunks, partsOf, 'words');

    expect(parts(partsWithin(2, 4))).toEqual([[2, 5, 6, 'burl-inline-modified']]);
    expect(parts(partsWithin(3, 9))).toEqual([[5, 7, 8, 'burl-inline-modified']]);
    expect(partsWithin(3, 4)).toEqual([]);
  });

  it('shows no parts of a conflict', () => {
    const { lines, partsWithin } = sideDecorations('old', hunks, partsOf, 'words', new Set([0]));

    expect(lineRanges(lines)[0]).toEqual([1, 2, 'burl-line-conflict']);
    expect(parts(partsWithin(1, 5))).toEqual([[5, 7, 8, 'burl-inline-modified']]);
  });
});

describe('unifiedDecorations', () => {
  it('finds the changed parts of deleted and added lines', () => {
    const document = buildUnified(oldLines, newLines, hunks);
    const { lines, partsWithin } = unifiedDecorations(document, hunks, partsOf, 'words');

    expect(document.text.split('\n')).toEqual([
      ...['one 1', 'two 1', 'one 2', 'two 2', 'more'],
      ...['same', 'gone', 'three 1', 'three 2'],
    ]);
    expect(lineRanges(lines)).toEqual([
      [1, 2, 'burl-line-deleted'],
      [3, 5, 'burl-line-added'],
      [7, 7, 'burl-line-deleted'],
      [8, 8, 'burl-line-deleted'],
      [9, 9, 'burl-line-added'],
    ]);
    expect(parts(partsWithin(2, 3))).toEqual([
      [2, 5, 6, 'burl-inline-deleted'],
      [3, 5, 6, 'burl-inline-added'],
    ]);
    expect(parts(partsWithin(6, 9))).toEqual([
      [8, 7, 8, 'burl-inline-deleted'],
      [9, 7, 8, 'burl-inline-added'],
    ]);
  });
});
