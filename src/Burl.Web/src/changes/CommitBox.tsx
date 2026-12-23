import { useState, type KeyboardEvent } from 'react';
import type { CommitResult } from '../api/changes';
import { fetchCommit } from '../api/history';
import { chordOf } from '../keyboard/chords';
import { useCommand, useKeymap } from '../keyboard/useCommand';
import { operationNames, type OperationKind } from '../operations/useOperation';
import { ErrorMessage } from '../ui/ErrorMessage';
import { UndoIcon } from '../ui/icons';
import { useCommitDraft } from './useCommitDraft';

/** The operation in progress, as the commit box needs it. */
export interface CommitOperation {
  kind: OperationKind;
  /** The message git prepared for the commit that concludes it; null for a rebase. */
  message: string | null;
  conflicts: number;
}

/** Why the commit button is disabled, or null when it can commit. */
function blocker(
  message: string,
  stagedCount: number,
  amend: boolean,
  pending: boolean,
  operation: CommitOperation | null,
): string | null {
  if (pending) {
    return 'Another change is running.';
  }
  if (operation?.kind === 'Rebase') {
    return 'A rebase is in progress: continue it instead.';
  }
  if (operation !== null && operation.conflicts > 0) {
    return 'Mark the conflicts as resolved first.';
  }
  if (message.trim() === '') {
    return 'Write a commit message.';
  }
  return stagedCount === 0 && !amend && operation === null ? 'Stage the changes to commit first.' : null;
}

/**
 * The commit message box under the change list. The draft is kept per repository for the window session. Amend
 * fills in the last commit's message when the box is empty. `Ctrl+Enter` commits; a refusal (a hook failed,
 * nothing staged) shows git's output and keeps the message, and so does a message changed while the commit runs. During a merge, cherry-pick or revert it
 * commits that, starting from git's message when there is no draft; during a rebase it does not commit, because the rebase commits as it continues.
 * The last commit can be undone: its changes stay staged and its message comes back into the box.
 */
export function CommitBox({
  repoId,
  head,
  operation,
  stagedCount,
  pending,
  failure,
  onDismissFailure,
  onCommit,
  onUndoCommit,
}: {
  repoId: string;
  /** The commit HEAD points to; null before the first commit. */
  head: string | null;
  operation: CommitOperation | null;
  stagedCount: number;
  pending: boolean;
  failure: Error | null;
  onDismissFailure: () => void;
  onCommit: (message: string, amend: boolean, onCommitted: (result: CommitResult) => void) => void;
  onUndoCommit: (commit: string) => void;
}) {
  const keymap = useKeymap();
  const { draft, change: changeDraft, replace: replaceDraft } = useCommitDraft(repoId);
  const [cleared, setCleared] = useState(false);
  const message = draft ?? (cleared ? '' : (operation?.message ?? ''));
  const [amend, setAmend] = useState(false);
  const [amendedMessage, setAmendedMessage] = useState<string | null>(null);
  const [committed, setCommitted] = useState<{ result: CommitResult; onto: string | null } | null>(null);
  const [loadFailure, setLoadFailure] = useState<Error | null>(null);
  const reason = blocker(message, stagedCount, amend, pending, operation);

  const change = (next: string) => {
    changeDraft(next);
    setCleared(next === '');
  };

  const toggleAmend = async (checked: boolean) => {
    setAmend(checked);
    setLoadFailure(null);
    if (checked && message.trim() === '' && head !== null) {
      try {
        const previous = (await fetchCommit(repoId, head)).message.replace(/\n+$/, '');
        setAmendedMessage(previous);
        replaceDraft(draft, previous);
      } catch (error) {
        setLoadFailure(error instanceof Error ? error : new Error(String(error)));
      }
    } else if (!checked && message === amendedMessage) {
      setAmendedMessage(null);
      change('');
    }
  };

  const commit = () => {
    if (reason !== null) {
      return;
    }
    setCommitted(null);
    onCommit(message, amend, (result) => {
      setCommitted({ result, onto: head });
      setAmend(false);
      setAmendedMessage(null);
      setCleared(true);
      replaceDraft(message, '');
    });
  };

  const undoBlocker =
    head === null
      ? 'There is no commit yet.'
      : operation !== null
        ? 'Finish the operation in progress first.'
        : pending
          ? 'Another change is running.'
          : null;

  const undoCommit = () => {
    if (head === null || undoBlocker !== null) {
      return;
    }
    setCommitted(null);
    setAmend(false);
    setAmendedMessage(null);
    // Until the status is read again, `head` is still the commit from before the one made here.
    onUndoCommit(committed?.onto === head ? committed.result.id : head);
  };

  useCommand('changes.undoCommit', undoCommit, undoBlocker === null);

  const onKeyDown = (event: KeyboardEvent) => {
    if (keymap.isPressed('changes.commit', chordOf(event.nativeEvent))) {
      event.preventDefault();
      commit();
    }
  };

  const shortcut = keymap.keys('changes.commit')[0];

  return (
    <section
      aria-label="Commit"
      className="mt-auto flex shrink-0 flex-col gap-1 border-t border-border bg-panel p-pad"
    >
      <textarea
        aria-label="Commit message"
        placeholder={shortcut === undefined ? 'Commit message' : `Commit message (${shortcut} to commit)`}
        rows={3}
        value={message}
        className="min-h-12 resize-y rounded-ui border border-border bg-bg px-1 py-0.5 font-mono text-small outline-none focus-visible:outline-2"
        onChange={(event) => {
          change(event.target.value);
        }}
        onKeyDown={onKeyDown}
      />
      <div className="flex items-center gap-2 text-small">
        <label
          className="flex items-center gap-1"
          title={
            head === null
              ? 'There is no commit yet.'
              : operation !== null
                ? 'Finish the operation in progress first.'
                : undefined
          }
        >
          <input
            type="checkbox"
            checked={amend}
            disabled={head === null || pending || operation !== null}
            onChange={(event) => {
              void toggleAmend(event.target.checked);
            }}
          />
          Amend last commit
        </label>
        <button
          type="button"
          aria-label="Undo last commit"
          title={undoBlocker ?? 'Undo the last commit: its changes stay staged'}
          disabled={undoBlocker !== null}
          className="ml-auto flex size-6 shrink-0 items-center justify-center rounded-ui border border-border text-muted enabled:hover:bg-hover enabled:hover:text-text disabled:opacity-60"
          onClick={undoCommit}
        >
          <UndoIcon />
        </button>
        <button
          type="button"
          disabled={reason !== null}
          title={reason ?? undefined}
          className="h-6 rounded-ui bg-accent px-3 text-accent-text disabled:opacity-60"
          onClick={commit}
        >
          {pending
            ? 'Working…'
            : amend
              ? 'Amend'
              : operation !== null && operation.kind !== 'Rebase'
                ? `Commit ${operationNames[operation.kind]}`
                : stagedCount > 0
                  ? `Commit ${String(stagedCount)}`
                  : 'Commit'}
        </button>
      </div>
      {loadFailure !== null && <ErrorMessage error={loadFailure} />}
      {failure !== null && (
        <div className="flex flex-col gap-1">
          <ErrorMessage error={failure} />
          <button
            type="button"
            className="self-end rounded-ui border border-border px-2 text-small hover:bg-hover"
            onClick={onDismissFailure}
          >
            Dismiss
          </button>
        </div>
      )}
      {committed !== null && failure === null && (
        <p role="status" className="truncate text-small text-muted" title={committed.result.summary}>
          Committed <span className="font-mono">{committed.result.id.slice(0, 7)}</span>{' '}
          {committed.result.summary}
        </p>
      )}
    </section>
  );
}
