import { useQuery } from '@tanstack/react-query';
import { useEffect, useRef } from 'react';
import { fetchLostCommits, type LostCommit } from '../api/branches';
import { queryKeys } from '../api/queryKeys';
import { useKeepsReflog } from '../app/useKeepsReflog';
import { absoluteTime, relativeTime } from '../history/relativeTime';
import { ErrorMessage } from '../ui/ErrorMessage';
import { Modal } from '../ui/Modal';
import { useNow } from '../ui/useNow';

const buttonClass = 'h-6 shrink-0 rounded-ui border border-border px-2 text-small hover:bg-hover';

type Commit = LostCommit['commit'];

function LostCommitRow({
  lost,
  now,
  onCreateBranch,
  onShowHistory,
}: {
  lost: LostCommit;
  now: Date;
  onCreateBranch: ((commit: Commit) => void) | undefined;
  onShowHistory: (commit: Commit) => void;
}) {
  const { commit, commits, lostBy } = lost;
  const date = new Date(lost.lostAt ?? commit.authorDate);
  return (
    <li
      aria-label={commit.subject}
      className="flex items-center gap-2 border-b border-border px-1 py-1.5 last:border-b-0"
    >
      <div className="min-w-0 flex-1">
        <div className="flex items-baseline gap-2">
          <span className="font-mono text-small text-muted">{commit.id.slice(0, 7)}</span>
          <span className="truncate" title={commit.subject}>
            {commit.subject}
          </span>
          {commits > 1 && (
            <span className="shrink-0 text-small text-muted">
              and {commits - 1} {commits === 2 ? 'commit' : 'commits'} before it
            </span>
          )}
        </div>
        <div className="truncate text-small text-muted" title={absoluteTime(date)}>
          {commit.authorName} · {relativeTime(date, now)}
          {lostBy !== null && ` · ${lostBy}`}
        </div>
      </div>
      <button
        type="button"
        className={buttonClass}
        onClick={() => {
          onShowHistory(commit);
        }}
      >
        Show
      </button>
      {onCreateBranch !== undefined && (
        <button
          type="button"
          className={buttonClass}
          onClick={() => {
            onCreateBranch(commit);
          }}
        >
          New branch…
        </button>
      )}
    </li>
  );
}

/** Lists the commits that only the reflogs still name, to look at them or to bring them back with a branch. */
export function LostCommitsDialog({
  repoId,
  onCreateBranch,
  onShowHistory,
  onClose,
}: {
  repoId: string;
  /** Absent in a repository Burl only reads. */
  onCreateBranch: ((commit: Commit) => void) | undefined;
  onShowHistory: (commit: Commit) => void;
  onClose: () => void;
}) {
  const closeButton = useRef<HTMLButtonElement>(null);
  const lost = useQuery({
    queryKey: queryKeys.lostCommits(repoId),
    queryFn: ({ signal }) => fetchLostCommits(repoId, signal),
    staleTime: 0,
  });
  const now = useNow();
  const keepsReflog = useKeepsReflog(repoId);

  useEffect(() => {
    closeButton.current?.focus();
  }, []);

  return (
    <Modal width="w-[720px]" labelledBy="lost-commits-title" onDismiss={onClose}>
      <h2 id="lost-commits-title" className="font-semibold">
        Lost commits
      </h2>
      <p className="text-small text-muted">
        Commits that no branch, tag or stash reaches any more, for example after a reset, an amended commit, a
        rebase or a deleted branch. Git removes them for good after a while, usually 30 days.
      </p>
      {lost.error !== null ? (
        <ErrorMessage error={lost.error} />
      ) : lost.data === undefined ? (
        <p className="py-4 text-center text-muted">Loading…</p>
      ) : lost.data.length === 0 ? (
        <p className="py-4 text-center text-muted">
          {keepsReflog
            ? 'There are no lost commits.'
            : 'This repository keeps no reflog, so git does not know which commits were lost.'}
        </p>
      ) : (
        <ul className="max-h-[50vh] overflow-y-auto rounded-ui border border-border bg-bg px-1">
          {lost.data.map((entry) => (
            <LostCommitRow
              key={entry.commit.id}
              lost={entry}
              now={now}
              onCreateBranch={onCreateBranch}
              onShowHistory={onShowHistory}
            />
          ))}
        </ul>
      )}
      <div className="mt-2 flex justify-end">
        <button
          ref={closeButton}
          type="button"
          className="h-7 rounded-ui border border-border px-3 hover:bg-hover"
          onClick={onClose}
        >
          Close
        </button>
      </div>
    </Modal>
  );
}
