import { useEffect, useRef, useState, type KeyboardEvent } from 'react';
import type { CommitResult } from '../api/changes';
import { fetchCommit } from '../api/history';
import { chordOf } from '../keyboard/chords';
import { useCommand, useKeymap } from '../keyboard/useCommand';
import { operationNames, type OperationKind } from '../operations/useOperation';
import { ContextMenu } from '../ui/ContextMenu';
import { ErrorMessage } from '../ui/ErrorMessage';
import { ClockIcon, UndoIcon } from '../ui/icons';
import { useCommitDraft } from './useCommitDraft';

/** The operation in progress, as the commit box needs it. */
export interface CommitOperation {
  kind: OperationKind;
  /** The message git prepared for the commit that concludes it; null for a rebase. */
  message: string | null;
  /** Its current commit is made, and it waits to continue with the next one. */
  waiting: boolean;
}

/** Longer first lines are cut off in git's own lists and on hosting sites. */
const summaryLimit = 72;
const characters = new Intl.Segmenter('en', { granularity: 'grapheme' });

function firstLine(message: string): string {
  return message.trimStart().split('\n', 1)[0]?.trimEnd() ?? '';
}

/** Why the commit button is disabled, or null when it can commit. */
function blocker(
  message: string,
  template: string | null,
  stagedCount: number,
  amend: boolean,
  pending: boolean,
  operation: CommitOperation | null,
  conflicts: number,
): string | null {
  if (pending) {
    return 'Another change is running.';
  }
  if (operation?.kind === 'Rebase') {
    return 'A rebase is in progress: continue it instead.';
  }
  if (conflicts > 0) {
    return 'Mark the conflicts as resolved first.';
  }
  if (operation?.waiting === true) {
    return `Continue the ${operationNames[operation.kind]} with the next commit.`;
  }
  if (stagedCount === 0 && (operation?.kind === 'CherryPick' || operation?.kind === 'Revert')) {
    return `Nothing is staged: stage changes or abort the ${operationNames[operation.kind]}.`;
  }
  if (message.trim() === '') {
    return 'Write a commit message.';
  }
  if (operation === null && message.trim() === template?.trim()) {
    return 'Fill in the commit template.';
  }
  return stagedCount === 0 && !amend && operation === null ? 'Stage the changes to commit first.' : null;
}

/**
 * The commit message box under the change list. The draft is kept per repository for the window session. Amend
 * fills in the last commit's message when the box is empty. `Ctrl+Enter` commits; a refusal (a hook failed,
 * nothing staged) shows git's output and keeps the message, and so does a message changed while the commit runs. During a merge, cherry-pick or revert it
 * commits that, starting from git's message when there is no draft; during a rebase it does not commit, because the rebase commits as it continues.
 * Without a draft the box starts with the commit template; as in git, the template alone is not a message. A message of
 * the last commits can be picked, and the one it replaces stays in that menu. The length of the first line is shown.
 * The last commit can be undone: its changes stay staged and its message comes back into the box.
 */
export function CommitBox({
  repoId,
  head,
  operation,
  conflicts,
  template = null,
  recentMessages = [],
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
  /** Files in conflict, also after a stash that is not an operation in progress. */
  conflicts: number;
  /** The text of the user's or repository's commit template. */
  template?: string | null;
  /** Messages of the last commits, newest first. */
  recentMessages?: readonly string[];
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
  const initial = (operation === null ? template : operation.message) ?? '';
  const message = draft ?? (cleared ? '' : initial);
  const textarea = useRef<HTMLTextAreaElement>(null);
  const [menu, setMenu] = useState<{ x: number; y: number } | null>(null);
  const [replaced, setReplaced] = useState<string | null>(null);
  const [amend, setAmend] = useState(false);
  const [amendedMessage, setAmendedMessage] = useState<string | null>(null);
  const [committed, setCommitted] = useState<{ result: CommitResult; onto: string | null } | null>(null);
  const [loadFailure, setLoadFailure] = useState<Error | null>(null);
  const summaryLength = [...characters.segment(firstLine(message))].length;
  const reason = blocker(message, template, stagedCount, amend, pending, operation, conflicts);

  const messageRequest = useRef<AbortController | null>(null);

  useEffect(
    () => () => {
      messageRequest.current?.abort();
    },
    [],
  );

  const change = (next: string) => {
    changeDraft(next);
    setCleared(next === '');
  };

  const toggleAmend = async (checked: boolean) => {
    setAmend(checked);
    setLoadFailure(null);
    messageRequest.current?.abort();
    const unwritten = message.trim() === '' || (draft === null && message === initial);
    if (checked && unwritten && head !== null) {
      const request = new AbortController();
      messageRequest.current = request;
      try {
        const previous = (await fetchCommit(repoId, head, request.signal)).message.replace(/\n+$/, '');
        if (!request.signal.aborted) {
          setAmendedMessage(previous);
          replaceDraft(draft, previous);
        }
      } catch (error) {
        if (!request.signal.aborted) {
          setLoadFailure(error instanceof Error ? error : new Error(String(error)));
        }
      }
    } else if (!checked && message === amendedMessage) {
      setAmendedMessage(null);
      changeDraft('');
      setCleared(false);
    }
  };

  const pickMessage = (picked: string) => {
    const isOwn = draft !== null && draft.trim() !== '' && !recentMessages.includes(draft.trim());
    setReplaced(isOwn && draft !== picked ? draft : null);
    change(picked);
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
      setReplaced(null);
      setCleared(operation !== null);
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
      <div className="flex h-5 items-center gap-2 text-small text-muted">
        <span>Message</span>
        {summaryLength > 0 && (
          <span
            title={`The first line has ${String(summaryLength)} characters. Longer than ${String(summaryLimit)} is cut off in many lists.`}
            className={`ml-auto font-mono ${summaryLength > summaryLimit ? 'font-semibold text-status-fail' : ''}`}
          >
            {summaryLength}/{summaryLimit}
          </span>
        )}
        <button
          type="button"
          aria-label="Recent messages"
          aria-haspopup="menu"
          title="Recent messages"
          disabled={recentMessages.length === 0 && replaced === null}
          className={`flex size-5 shrink-0 items-center justify-center rounded-ui enabled:hover:bg-hover enabled:hover:text-text disabled:opacity-60 ${
            summaryLength > 0 ? '' : 'ml-auto'
          }`}
          onClick={(event) => {
            const bounds = event.currentTarget.getBoundingClientRect();
            setMenu({ x: bounds.left, y: bounds.bottom });
          }}
        >
          <ClockIcon />
        </button>
      </div>
      {menu !== null && (
        <ContextMenu
          x={menu.x}
          y={menu.y}
          label="Recent messages"
          onClose={() => {
            setMenu(null);
            textarea.current?.focus();
          }}
          actions={[
            ...(replaced === null
              ? []
              : [
                  {
                    label: `Your message: ${firstLine(replaced)}`,
                    title: replaced,
                    onSelect: () => {
                      pickMessage(replaced);
                    },
                  },
                ]),
            ...recentMessages.map((recent) => ({
              label: firstLine(recent),
              title: recent,
              onSelect: () => {
                pickMessage(recent);
              },
            })),
          ]}
        />
      )}
      <textarea
        ref={textarea}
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
