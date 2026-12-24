import type { ConflictSide } from '../api/operations';
import type { ChangeItem } from './changeGroups';
import { describeConflict, sideAction } from './conflictActions';

const buttonClass =
  'shrink-0 rounded-ui border border-border bg-bg px-2 text-small hover:bg-hover disabled:text-muted disabled:hover:bg-bg';

const sides: readonly ConflictSide[] = ['Head', 'Incoming'];

/** Above the diff of a conflicted file that is not in the merge view: what happened to it, and the ways to resolve it. */
export function ConflictBar({
  item,
  missing,
  pending,
  onMergeView,
  onTake,
  onResolve,
}: {
  item: ChangeItem;
  /** The working tree does not have the file now. */
  missing: boolean;
  pending: boolean;
  /** Absent when the versions are not text that can be merged. */
  onMergeView: (() => void) | undefined;
  /** This and `onResolve` are absent where the repository cannot be changed. */
  onTake: ((side: ConflictSide) => void) | undefined;
  onResolve: (() => void) | undefined;
}) {
  const actions = sides
    .map((side) => ({ side, ...sideAction(item, side) }))
    .filter(({ blocker }) => blocker === null);
  return (
    <div
      role="note"
      aria-label="Conflict"
      className="flex flex-wrap items-center gap-2 border-b border-border bg-panel-2 px-pad py-1 text-small"
    >
      <span className="min-w-0 flex-1">
        {describeConflict(item)}
        {missing && item.isSubmodule !== true && ' The working tree does not have it.'}
      </span>
      {onMergeView !== undefined && (
        <button type="button" className={buttonClass} onClick={onMergeView}>
          Merge view
        </button>
      )}
      {onTake !== undefined &&
        actions.map(({ side, label }) => (
          <button
            key={side}
            type="button"
            className={buttonClass}
            disabled={pending}
            onClick={() => {
              onTake(side);
            }}
          >
            {label}…
          </button>
        ))}
      {onResolve !== undefined && (
        <button type="button" className={buttonClass} disabled={pending} onClick={onResolve}>
          Mark as resolved
        </button>
      )}
    </div>
  );
}
