import type { components } from '../api/schema';

export type GraphRow = components['schemas']['GraphRow'];

/** Horizontal distance between two lanes, in pixels. */
export const laneWidth = 14;

/** Lanes drawn at most; lines further right are clipped. */
export const maxDrawnLanes = 24;

/** The lines of one row that share a colour. */
export interface GraphPath {
  colour: string;
  /** SVG path data within one row. */
  d: string;
}

export function laneX(lane: number): number {
  return lane * laneWidth + laneWidth / 2;
}

/** CSS colour of a lane: the eight lane tokens repeat. */
export function laneColour(lane: number): string {
  return `var(--lane-${String(lane % 8)})`;
}

/**
 * The lines of one row of `height` pixels in a column of `lanes` lanes, one path per colour: a repository with
 * hundreds of parallel branches has as many lines in every row. Lines that pass by run from the top to the bottom,
 * lines into the commit end at its node in the middle, lines to its parents start there. A line that changes lanes
 * bends with a curve; it takes the colour of the lane it continues in. Lines beyond the column are left out.
 */
export function rowPaths(row: GraphRow, height: number, lanes: number): GraphPath[] {
  const paths = new Map<string, string>();
  for (const line of row.lines) {
    if (line.from < lanes || line.to < lanes) {
      const colour = laneColour(line.kind === 'IntoCommit' ? line.from : line.to);
      paths.set(colour, (paths.get(colour) ?? '') + linePath(line, laneX(row.lane), height));
    }
  }
  return Array.from(paths, ([colour, d]) => ({ colour, d }));
}

function linePath(line: GraphRow['lines'][number], node: number, height: number): string {
  const middle = height / 2;
  const from = laneX(line.from);
  const to = laneX(line.to);
  switch (line.kind) {
    case 'IntoCommit':
      return from === node
        ? `M${fmt(from)} 0V${fmt(middle)}`
        : `M${fmt(from)} 0Q${fmt(from)} ${fmt(middle)} ${fmt(node)} ${fmt(middle)}`;
    case 'FromCommit':
      return to === node
        ? `M${fmt(node)} ${fmt(middle)}V${fmt(height)}`
        : `M${fmt(node)} ${fmt(middle)}Q${fmt(to)} ${fmt(middle)} ${fmt(to)} ${fmt(height)}`;
    default:
      return from === to
        ? `M${fmt(from)} 0V${fmt(height)}`
        : `M${fmt(from)} 0C${fmt(from)} ${fmt(middle)} ${fmt(to)} ${fmt(middle)} ${fmt(to)} ${fmt(height)}`;
  }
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
