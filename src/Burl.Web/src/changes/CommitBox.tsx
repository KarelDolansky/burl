import { useState, type KeyboardEvent } from 'react';
import type { CommitResult } from '../api/changes';
import { fetchCommit } from '../api/history';
import { chordOf } from '../keyboard/chords';
import { useKeymap } from '../keyboard/useCommand';
import { ErrorMessage } from '../ui/ErrorMessage';

const draftKey = (repoId: string) => `burl.commit-draft.${repoId}`;

function readDraft(repoId: string): string {
  return sessionStorage.getItem(draftKey(repoId)) ?? '';
}

function writeDraft(repoId: string, message: string): void {
  if (message === '') {
    sessionStorage.removeItem(draftKey(repoId));
  } else {
    sessionStorage.setItem(draftKey(repoId), message);
  }
}

/** The merge or rebase in progress, as the commit box needs it. */
export interface CommitOperation {
  kind: 'Merge' | 'Rebase';
  /** Merge: the message git prepared. */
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
 * nothing staged) shows git's output and keeps the message. During a merge it commits the merge, starting from git's
 * message when there is no draft; during a rebase it does not commit, because the rebase commits as it continues.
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
}) {
  const keymap = useKeymap();
  const [message, setMessage] = useState(() => readDraft(repoId) || (operation?.message ?? ''));
  const [amend, setAmend] = useState(false);
  const [amendedMessage, setAmendedMessage] = useState<string | null>(null);
  const [committed, setCommitted] = useState<CommitResult | null>(null);
  const [loadFailure, setLoadFailure] = useState<Error | null>(null);
  const reason = blocker(message, stagedCount, amend, pending, operation);

  const change = (next: string) => {
    setMessage(next);
    writeDraft(repoId, next);
  };

  const toggleAmend = async (checked: boolean) => {
    setAmend(checked);
    setLoadFailure(null);
    if (checked && message.trim() === '' && head !== null) {
      try {
        const previous = (await fetchCommit(repoId, head)).message.replace(/\n+$/, '');
        setAmendedMessage(previous);
        change(previous);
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
      setCommitted(result);
      setAmend(false);
      setAmendedMessage(null);
      change('');
    });
  };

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
                ? 'Not during a merge or rebase.'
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
          disabled={reason !== null}
          title={reason ?? undefined}
          className="ml-auto h-6 rounded-ui bg-accent px-3 text-accent-text disabled:opacity-60"
          onClick={commit}
        >
          {pending
            ? 'Working…'
            : amend
              ? 'Amend'
              : operation?.kind === 'Merge'
                ? 'Commit merge'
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
        <p role="status" className="truncate text-small text-muted" title={committed.summary}>
          Committed <span className="font-mono">{committed.id.slice(0, 7)}</span> {committed.summary}
        </p>
      )}
    </section>
  );
}
