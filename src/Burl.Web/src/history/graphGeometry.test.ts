import { describe, expect, it } from 'vitest';
import { laneColour, laneCount, laneX, rowPaths, type GraphRow } from './graphGeometry';

describe('rowPaths', () => {
  it('draws straight lines when nothing changes lanes', () => {
    const row: GraphRow = {
      lane: 0,
      lines: [
        { kind: 'IntoCommit', from: 0, to: 0 },
        { kind: 'Through', from: 1, to: 1 },
        { kind: 'FromCommit', from: 0, to: 0 },
      ],
    };

    expect(rowPaths(row, 20, 2)).toEqual([
      { colour: 'var(--lane-0)', d: 'M7 0V10M7 10V20' },
      { colour: 'var(--lane-1)', d: 'M21 0V20' },
    ]);
  });

  it('bends lines that change lanes and colours them by the lane they continue in', () => {
    const row: GraphRow = {
      lane: 0,
      lines: [
        { kind: 'IntoCommit', from: 1, to: 0 },
        { kind: 'Through', from: 2, to: 1 },
        { kind: 'FromCommit', from: 0, to: 2 },
      ],
    };

    expect(rowPaths(row, 20, 3)).toEqual([
      { colour: 'var(--lane-1)', d: 'M21 0Q21 10 7 10M35 0C35 10 21 10 21 20' },
      { colour: 'var(--lane-2)', d: 'M7 10Q35 10 35 20' },
    ]);
  });

  it('leaves out the lines beyond the column', () => {
    const row: GraphRow = {
      lane: 5,
      lines: [
        { kind: 'Through', from: 1, to: 1 },
        { kind: 'Through', from: 2, to: 1 },
        { kind: 'Through', from: 3, to: 3 },
        { kind: 'IntoCommit', from: 5, to: 5 },
      ],
    };

    expect(rowPaths(row, 20, 2)).toEqual([{ colour: 'var(--lane-1)', d: 'M21 0V20M35 0C35 10 21 10 21 20' }]);
  });
});

describe('laneCount', () => {
  it('counts the widest lane of any node or line', () => {
    expect(laneCount([])).toBe(0);
    expect(
      laneCount([
        { lane: 0, lines: [{ kind: 'FromCommit', from: 0, to: 3 }] },
        { lane: 1, lines: [] },
      ]),
    ).toBe(4);
  });
});

describe('lanes', () => {
  it('centres a lane in its column and repeats the eight colours', () => {
    expect(laneX(2)).toBe(35);
    expect(laneColour(3)).toBe('var(--lane-3)');
    expect(laneColour(10)).toBe('var(--lane-2)');
  });
});
