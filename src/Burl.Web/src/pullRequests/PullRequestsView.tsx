import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useRef, type KeyboardEvent } from 'react';
import { useParams, useSearchParams } from 'react-router';
import { fetchPullRequests, type PullRequestList } from '../api/github';
import { queryKeys } from '../api/queryKeys';
import { CheckMark } from '../github/CheckMark';
import { gitHubQuery, hasRunningChecks } from '../github/gitHubQuery';
import { GitHubNotice } from '../github/GitHubNotice';
import { useGitHub } from '../github/useGitHub';
import { absoluteTime, relativeTime } from '../history/relativeTime';
import { DismissibleError } from '../ui/DismissibleError';
import { listMoveTarget } from '../ui/listKeys';
import { PaneHeader } from '../ui/PaneHeader';
import { SplitPane } from '../ui/SplitPane';
import { useNow } from '../ui/useNow';
import { useSelectionAhead } from '../ui/useSelectionAhead';
import { useViewList } from '../workspace/viewFocus';
import { pullRequestState } from './labels';
import { PullRequestDetailPane } from './PullRequestDetailPane';

function selectedNumber(parameter: string | null): number | null {
  const number = Number(parameter);
  return Number.isInteger(number) && number > 0 ? number : null;
}

/** "3 open", or "50 of 120 open" when the list holds only the most recently updated ones. */
function openCount({ pullRequests, total }: PullRequestList): string {
  return total > pullRequests.length
    ? `${String(pullRequests.length)} of ${String(total)} open`
    : `${String(total)} open`;
}

/**
 * Pull requests view: the open pull requests of the repository on github.com, most recently updated first, and the
 * selected one (`?number=`, also one that is not open any more) with its reviews and checks. Shows why when there is
 * nothing to show.
 */
export function PullRequestsView() {
  const { repoId = '' } = useParams();
  const [search, setSearch] = useSearchParams();
  const gitHub = useGitHub(repoId);
  const queryClient = useQueryClient();
  const open = useQuery({
    queryKey: queryKeys.gitHubPullRequests(repoId),
    queryFn: () => fetchPullRequests(repoId),
    ...gitHubQuery<PullRequestList>((list) => list.pullRequests.some(hasRunningChecks)),
  });
  const pullRequests = open.data?.pullRequests ?? [];
  const now = useNow();
  const number = selectedNumber(search.get('number'));
  const { ahead, move } = useSelectionAhead<number>(search.get('number'), (next) => {
    setSearch(
      (previous) => {
        const changed = new URLSearchParams(previous);
        changed.set('number', String(next));
        return changed;
      },
      { replace: true, flushSync: true },
    );
  });
  const find = (wanted: number | null) =>
    pullRequests.find((pullRequest) => pullRequest.number === wanted) ?? null;
  const opened = find(number);
  const selected = find(ahead ?? number);
  const list = useRef<HTMLDivElement>(null);
  useViewList(list, pullRequests.length > 0);

  const onKeyDown = (event: KeyboardEvent) => {
    const current = pullRequests.findIndex((pullRequest) => pullRequest.number === selected?.number);
    const target = listMoveTarget(event, current, pullRequests.length);
    const pullRequest = target === null ? undefined : pullRequests[target];
    if (pullRequest !== undefined) {
      event.preventDefault();
      move(pullRequest.number);
    }
  };

  return (
    <SplitPane
      storageKey="burl.pullRequests.detailWidth"
      defaultWidth={420}
      fixed="right"
      left={
        <>
          <PaneHeader
            title="Pull requests"
            detail={open.data === undefined ? undefined : openCount(open.data)}
          >
            <button
              type="button"
              className="rounded-ui border border-border px-2 hover:bg-hover disabled:text-muted"
              disabled={open.isFetching}
              onClick={() => {
                void queryClient.invalidateQueries({ queryKey: queryKeys.gitHubData(repoId) });
              }}
            >
              Refresh
            </button>
          </PaneHeader>
          {gitHub.failure !== null && <DismissibleError error={gitHub.failure} onDismiss={gitHub.dismiss} />}
          {open.error !== null && <GitHubNotice error={open.error} />}
          {open.data?.pullRequests.length === 0 && <p className="p-pad text-muted">No open pull requests.</p>}
          {pullRequests.length > 0 && (
            <div
              ref={list}
              role="listbox"
              aria-label="Pull requests"
              data-view-list
              aria-activedescendant={
                selected === null ? undefined : `pull-request-${String(selected.number)}`
              }
              tabIndex={0}
              className="min-h-0 flex-1 overflow-y-auto bg-panel outline-none focus-visible:outline-2"
              onKeyDown={onKeyDown}
            >
              {pullRequests.map((pullRequest) => {
                const updated = new Date(pullRequest.updatedAt);
                const isSelected = pullRequest.number === selected?.number;
                return (
                  <div
                    key={pullRequest.number}
                    id={`pull-request-${String(pullRequest.number)}`}
                    role="option"
                    aria-selected={isSelected}
                    aria-label={`#${String(pullRequest.number)} ${pullRequest.title}`}
                    className={`flex h-row cursor-default items-center gap-2 px-pad ${
                      isSelected ? 'bg-select' : 'hover:bg-hover'
                    }`}
                    onClick={() => {
                      list.current?.focus({ preventScroll: true });
                      move(pullRequest.number);
                    }}
                  >
                    <span className="w-12 shrink-0 font-mono text-small text-muted">
                      #{pullRequest.number}
                    </span>
                    <span className="min-w-0 flex-1 truncate" title={pullRequest.title}>
                      {pullRequest.title}
                    </span>
                    {pullRequest.isDraft && (
                      <span className="shrink-0 rounded-full border border-border bg-panel-2 px-1 text-[11px] text-muted">
                        {pullRequestState(pullRequest).toLowerCase()}
                      </span>
                    )}
                    {pullRequest.checks === null ? (
                      <span className="w-4 shrink-0" />
                    ) : (
                      <CheckMark state={pullRequest.checks} />
                    )}
                    <span className="w-[9em] shrink-0 truncate text-muted">{pullRequest.author ?? ''}</span>
                    <span className="w-[5.6em] shrink-0 text-right text-muted" title={absoluteTime(updated)}>
                      {relativeTime(updated, now)}
                    </span>
                  </div>
                );
              })}
            </div>
          )}
        </>
      }
      right={
        number === null || (opened === null && open.isError) ? (
          <div className="flex flex-1 items-center justify-center bg-bg text-muted">
            Select a pull request to see its reviews and checks.
          </div>
        ) : (
          <PullRequestDetailPane
            key={number}
            repoId={repoId}
            number={number}
            summary={opened}
            onOpenPage={gitHub.openPage}
          />
        )
      }
    />
  );
}
