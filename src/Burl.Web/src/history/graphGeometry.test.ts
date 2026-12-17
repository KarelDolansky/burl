import { describe, expect, it } from 'vitest';
import { laneColour, laneCount, laneX, rowSegments, type GraphRow } from './graphGeometry';

describe('rowSegments', () => {
  it('draws straight lines when nothing changes lanes', () => {
    const row: GraphRow = {
      lane: 0,
      lines: [
        { kind: 'IntoCommit', from: 0, to: 0 },
        { kind: 'Through', from: 1, to: 1 },
        { kind: 'FromCommit', from: 0, to: 0 },
      ],
    };

    expect(rowSegments(row, 20)).toEqual([
      { d: 'M7 0V10', lane: 0 },
      { d: 'M21 0V20', lane: 1 },
      { d: 'M7 10V20', lane: 0 },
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

    expect(rowSegments(row, 20)).toEqual([
      { d: 'M21 0Q21 10 7 10', lane: 1 },
      { d: 'M35 0C35 10 21 10 21 20', lane: 1 },
      { d: 'M7 10Q35 10 35 20', lane: 2 },
    ]);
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
