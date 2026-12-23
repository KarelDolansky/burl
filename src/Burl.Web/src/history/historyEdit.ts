import type { EditableCommit, HistoryEditAction, HistoryEditStep } from '../api/operations';

/** A commit in the list of an edit of the history, which is newest first. */
export interface HistoryEditRow {
  commit: EditableCommit;
  action: HistoryEditAction;
  /** The message the user wrote for it; null for the one it gets by itself. */
  message: string | null;
}

export function editRows(commits: readonly EditableCommit[]): HistoryEditRow[] {
  return commits.map((commit) => ({ commit, action: 'Keep', message: null }));
}

/** The rows with the one at `index` moved by `offset`; the same rows when it is at the end already. */
export function moveRow(
  rows: readonly HistoryEditRow[],
  index: number,
  offset: 1 | -1,
): readonly HistoryEditRow[] {
  const row = rows[index];
  const other = rows[index + offset];
  if (row === undefined || other === undefined) {
    return rows;
  }
  return rows.with(index, other).with(index + offset, row);
}

export function changeRow(
  rows: readonly HistoryEditRow[],
  index: number,
  change: Partial<Pick<HistoryEditRow, 'action' | 'message'>>,
): readonly HistoryEditRow[] {
  const row = rows[index];
  return row === undefined ? rows : rows.with(index, { ...row, ...change });
}

/** The kept commit that the squashed one at `index` goes into, or null when there is none below it. */
export function squashTarget(rows: readonly HistoryEditRow[], index: number): HistoryEditRow | null {
  return rows.slice(index + 1).find((row) => row.action === 'Keep') ?? null;
}

/**
 * The message of the kept commit at `index`: the user's, or its own followed by those of the commits squashed into it,
 * oldest first. `fixup!` commits add nothing, as in git.
 */
export function resultingMessage(rows: readonly HistoryEditRow[], index: number): string {
  const row = rows[index];
  if (row === undefined) {
    return '';
  }
  if (row.message !== null) {
    return row.message;
  }
  const above = rows.slice(0, index);
  const squashed = above
    .slice(above.findLastIndex((other) => other.action === 'Keep') + 1)
    .filter((other) => other.action === 'Squash' && !other.commit.message.startsWith('fixup! '))
    .map((other) => other.commit.message)
    .reverse();
  return [row.commit.message, ...squashed].join('\n\n');
}

/** Whether the kept commit at `index` gets another message than it has. */
export function hasNewMessage(rows: readonly HistoryEditRow[], index: number): boolean {
  const row = rows[index];
  return (
    row?.action === 'Keep' &&
    resultingMessage(rows, index).trim() !== row.commit.message.replaceAll('\r\n', '\n').trim()
  );
}

/** Why the edit cannot be made, or null. `commits` are the commits as they are now. */
export function editProblem(
  rows: readonly HistoryEditRow[],
  commits: readonly EditableCommit[],
): string | null {
  const oldest = rows.findLast((row) => row.action !== 'Drop');
  if (oldest === undefined) {
    return 'At least one commit must stay.';
  }
  if (oldest.action === 'Squash') {
    return `There is no commit below ${oldest.commit.id.slice(0, 7)} to squash it into.`;
  }
  const unnamed = rows.find(
    (row, index) => row.action === 'Keep' && resultingMessage(rows, index).trim() === '',
  );
  if (unnamed !== undefined && unnamed.message !== null) {
    return `The message of ${unnamed.commit.id.slice(0, 7)} is empty.`;
  }
  const unchanged = rows.every(
    (row, index) =>
      row.action === 'Keep' && row.commit.id === commits[index]?.id && !hasNewMessage(rows, index),
  );
  return unchanged ? 'Nothing is changed yet.' : null;
}

/** The steps of the edit, oldest first as git applies them. */
export function editSteps(rows: readonly HistoryEditRow[]): HistoryEditStep[] {
  return rows
    .map((row, index) => ({
      commit: row.commit.id,
      action: row.action,
      message: hasNewMessage(rows, index) ? resultingMessage(rows, index) : null,
    }))
    .reverse();
}
