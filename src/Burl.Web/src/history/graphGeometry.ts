import type { components } from '../api/schema';

export type GraphRow = components['schemas']['GraphRow'];

/** Horizontal distance between two lanes, in pixels. */
export const laneWidth = 14;

/** Lanes drawn at most; lines further right are clipped. */
export const maxDrawnLanes = 24;

export interface GraphSegment {
  /** SVG path data within one row. */
  d: string;
  /** Lane whose colour the segment takes. */
  lane: number;
}

export function laneX(lane: number): number {
  return lane * laneWidth + laneWidth / 2;
}

/** CSS colour of a lane: the eight lane tokens repeat. */
export function laneColour(lane: number): string {
  return `var(--lane-${String(lane % 8)})`;
}

/**
 * The line segments of one row of `height` pixels: lines that pass by run from the top to the bottom, lines into
 * the commit end at its node in the middle, lines to its parents start there. A segment that changes lanes bends
 * with a curve; it takes the colour of the lane it continues in.
 */
export function rowSegments(row: GraphRow, height: number): GraphSegment[] {
  const middle = height / 2;
  const node = laneX(row.lane);
  return row.lines.map((line) => {
    const from = laneX(line.from);
    const to = laneX(line.to);
    switch (line.kind) {
      case 'IntoCommit':
        return {
          d:
            from === node
              ? `M${fmt(from)} 0V${fmt(middle)}`
              : `M${fmt(from)} 0Q${fmt(from)} ${fmt(middle)} ${fmt(node)} ${fmt(middle)}`,
          lane: line.from,
        };
      case 'FromCommit':
        return {
          d:
            to === node
              ? `M${fmt(node)} ${fmt(middle)}V${fmt(height)}`
              : `M${fmt(node)} ${fmt(middle)}Q${fmt(to)} ${fmt(middle)} ${fmt(to)} ${fmt(height)}`,
          lane: line.to,
        };
      default:
        return {
          d:
            from === to
              ? `M${fmt(from)} 0V${fmt(height)}`
              : `M${fmt(from)} 0C${fmt(from)} ${fmt(middle)} ${fmt(to)} ${fmt(middle)} ${fmt(to)} ${fmt(height)}`,
          lane: line.to,
        };
    }
  });
}

/** Lanes the rows use, which sets the width of the graph column. */
export function laneCount(rows: readonly GraphRow[]): number {
  let count = 0;
  for (const row of rows) {
    count = Math.max(count, row.lane + 1);
    for (const line of row.lines) {
      count = Math.max(count, line.from + 1, line.to + 1);
    }
  }
  return count;
}

function fmt(value: number): string {
  return String(Math.round(value * 10) / 10);
}
