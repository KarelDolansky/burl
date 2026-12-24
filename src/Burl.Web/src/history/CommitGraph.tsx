import { laneColour, laneWidth, laneX, rowPaths, type GraphRow } from './graphGeometry';

/** The graph cell of one commit row (docs/design.md, "Commit graph"): 2 px lines, an 8 px node, merges hollow. It takes at most 30 % of the list. */
export function CommitGraph({
  row,
  lanes,
  height,
  merge,
}: {
  row: GraphRow;
  /** Lanes the column has room for. */
  lanes: number;
  height: number;
  merge: boolean;
}) {
  const colour = laneColour(row.lane);
  return (
    <svg
      aria-hidden="true"
      width={lanes * laneWidth}
      height={height}
      className="max-w-[30cqw] shrink-0 overflow-hidden"
      data-lane={row.lane}
    >
      {rowPaths(row, height, lanes).map((path) => (
        <path key={path.colour} d={path.d} fill="none" stroke={path.colour} strokeWidth={2} />
      ))}
      <circle
        cx={laneX(row.lane)}
        cy={height / 2}
        r={merge ? 3.5 : 4}
        fill={merge ? 'var(--panel)' : colour}
        stroke={merge ? colour : 'var(--panel)'}
        strokeWidth={2}
      />
    </svg>
  );
}
