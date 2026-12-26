import { useEffect, useRef, useState, type KeyboardEvent } from 'react';
import type { EditableHistory } from '../api/operations';
import { ErrorMessage } from '../ui/ErrorMessage';
import { listMoveTarget } from '../ui/listKeys';
import { Modal } from '../ui/Modal';
import {
  changeRow,
  editProblem,
  hasNewMessage,
  moveRow,
  resultingMessage,
  squashTarget,
  type HistoryEditRow,
} from './historyEdit';

const buttonClass = 'h-7 rounded-ui border border-border px-3 hover:bg-hover disabled:opacity-60';

function subject(row: HistoryEditRow): string {
  return row.commit.message.split('\n', 1)[0] ?? '';
}

/** What the edit does to a commit, in a word; null when it only stays. */
function mark(rows: readonly HistoryEditRow[], index: number): string | null {
  switch (rows[index]?.action) {
    case 'Drop':
      return 'dropped';
    case 'Squash':
      return 'squashed';
    default:
      return hasNewMessage(rows, index) ? 'new message' : null;
  }
}

/**
 * Edits the last commits of a branch: their order, which are squashed or dropped, and the message of the selected one.
 * The arrow keys select a commit, with Alt they move it.
 */
export function HistoryEditDialog({
  branch,
  history,
  rows,
  keepsReflog,
  pending,
  error,
  onChange,
  onSubmit,
  onCancel,
}: {
  branch: string;
  history: EditableHistory;
  rows: readonly HistoryEditRow[];
  keepsReflog: boolean;
  pending: boolean;
  error: Error | null;
  onChange: (rows: readonly HistoryEditRow[]) => void;
  onSubmit: () => void;
  onCancel: () => void;
}) {
  const list = useRef<HTMLUListElement>(null);
  const [selectedId, setSelectedId] = useState(rows.at(-1)?.commit.id ?? '');
  const selected = Math.max(
    0,
    rows.findIndex((row) => row.commit.id === selectedId),
  );
  const row = rows[selected];
  const problem = editProblem(rows, history.commits);
  const target = squashTarget(rows, selected);

  useEffect(() => {
    list.current?.focus();
  }, []);

  useEffect(() => {
    list.current?.children[selected]?.scrollIntoView({ block: 'nearest' });
  }, [selected]);

  const move = (offset: 1 | -1) => {
    onChange(moveRow(rows, selected, offset));
  };

  const toggle = (action: 'Squash' | 'Drop') => {
    onChange(changeRow(rows, selected, { action: row?.action === action ? 'Keep' : action }));
  };

  const onListKeyDown = (event: KeyboardEvent) => {
    if (event.altKey && (event.key === 'ArrowUp' || event.key === 'ArrowDown')) {
      event.preventDefault();
      if (!pending) {
        move(event.key === 'ArrowUp' ? -1 : 1);
      }
      return;
    }
    const next = listMoveTarget(event, selected, rows.length);
    const nextRow = next === null ? undefined : rows[next];
    if (nextRow !== undefined) {
      event.preventDefault();
      setSelectedId(nextRow.commit.id);
    }
  };

  return (
    <Modal width="w-[720px]" labelledBy="history-edit-title" onDismiss={pending ? undefined : onCancel}>
      <h2 id="history-edit-title" className="font-semibold">
        Edit commits of {branch}
      </h2>
      <p className="text-small text-muted">
        Changed commits and those above them get new ids.{' '}
        {keepsReflog
          ? 'The old ones stay among the lost commits of the Branches view for a while.'
          : 'This repository keeps no reflog, so nothing finds the old ones unless a branch or tag has them.'}
      </p>
      <div className="flex flex-wrap gap-2" role="group" aria-label="Selected commit">
        <button
          type="button"
          className={buttonClass}
          title="Alt+Up"
          disabled={pending || selected === 0}
          onClick={() => {
            move(-1);
          }}
        >
          Move up
        </button>
        <button
          type="button"
          className={buttonClass}
          title="Alt+Down"
          disabled={pending || selected === rows.length - 1}
          onClick={() => {
            move(1);
          }}
        >
          Move down
        </button>
        <button
          type="button"
          aria-pressed={row?.action === 'Squash'}
          className={`${buttonClass} aria-pressed:border-accent aria-pressed:bg-select`}
          disabled={pending || (target === null && row?.action !== 'Squash')}
          onClick={() => {
            toggle('Squash');
          }}
        >
          Squash into the one below
        </button>
        <button
          type="button"
          aria-pressed={row?.action === 'Drop'}
          className={`${buttonClass} aria-pressed:border-del-strong aria-pressed:bg-del-bg`}
          disabled={pending}
          onClick={() => {
            toggle('Drop');
          }}
        >
          Drop
        </button>
      </div>
      <ul
        ref={list}
        role="listbox"
        aria-label="Commits, newest first"
        aria-activedescendant={row === undefined ? undefined : `history-edit-${row.commit.id}`}
        tabIndex={0}
        className="max-h-[36vh] min-h-16 overflow-y-auto rounded-ui border border-border bg-bg"
        onKeyDown={onListKeyDown}
      >
        {rows.map((entry, index) => {
          const note = mark(rows, index);
          return (
            <li
              key={entry.commit.id}
              id={`history-edit-${entry.commit.id}`}
              role="option"
              aria-selected={index === selected}
              className="flex h-row cursor-default items-center gap-2 px-2 aria-selected:bg-select"
              onMouseDown={() => {
                setSelectedId(entry.commit.id);
              }}
            >
              <span className="shrink-0 font-mono text-small text-muted">{entry.commit.id.slice(0, 7)}</span>{' '}
              <span
                className={`min-w-0 flex-1 truncate ${entry.action === 'Drop' ? 'text-muted line-through' : ''} ${
                  entry.action === 'Squash' ? 'pl-4 text-muted' : ''
                }`}
                title={subject(entry)}
              >
                {subject(entry)}
              </span>{' '}
              {note !== null && (
                <span
                  className={`shrink-0 text-small ${
                    index === selected ? '' : entry.action === 'Drop' ? 'text-del-mark' : 'text-accent'
                  }`}
                >
                  {note}
                </span>
              )}
            </li>
          );
        })}
      </ul>
      {row?.action === 'Keep' ? (
        <label className="flex flex-col gap-1 text-small">
          Message of {row.commit.id.slice(0, 7)}
          <textarea
            value={resultingMessage(rows, selected)}
            rows={6}
            disabled={pending}
            className="resize-y rounded-ui border border-border bg-bg px-1 py-0.5 font-mono"
            onChange={(event) => {
              onChange(changeRow(rows, selected, { message: event.target.value }));
            }}
          />
        </label>
      ) : (
        <p className="text-small text-muted">
          {row?.action === 'Drop'
            ? 'The commit leaves the branch with its changes.'
            : target === null
              ? 'There is no commit below to squash it into.'
              : `Its changes go into ${target.commit.id.slice(0, 7)} ${subject(target)}, where the message is edited.`}
        </p>
      )}
      {error !== null && <ErrorMessage error={error} />}
      <div className="mt-2 flex items-center justify-end gap-2">
        <p className="min-w-0 flex-1 text-small text-muted" role="status">
          {pending ? 'Rewriting…' : problem}
        </p>
        <button
          type="button"
          disabled={pending || problem !== null}
          className={`${buttonClass} border-accent bg-accent text-accent-text hover:bg-accent`}
          onClick={onSubmit}
        >
          Rewrite commits
        </button>
        <button type="button" className={buttonClass} disabled={pending} onClick={onCancel}>
          Cancel
        </button>
      </div>
    </Modal>
  );
}
