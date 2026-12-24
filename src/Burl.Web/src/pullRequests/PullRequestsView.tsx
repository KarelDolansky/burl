import { useQuery } from '@tanstack/react-query';
import { useRef, useState, type KeyboardEvent } from 'react';
import { useParams, useSearchParams } from 'react-router';
import { fetchPullRequests, type PullRequestSummary } from '../api/github';
import { queryKeys } from '../api/queryKeys';
import { CheckMark } from '../github/CheckMark';
import { GitHubNotice } from '../github/GitHubNotice';
import { useGitHub } from '../github/useGitHub';
import { absoluteTime, relativeTime } from '../history/relativeTime';
import { DismissibleError } from '../ui/DismissibleError';
import { listMoveTarget } from '../ui/listKeys';
import { PaneHeader } from '../ui/PaneHeader';
import { SplitPane } from '../ui/SplitPane';
import { useNow } from '../ui/useNow';
import { useViewList } from '../workspace/viewFocus';
import { pullRequestState } from './labels';
import { PullRequestDetailPane } from './PullRequestDetailPane';

/** Pull requests change while people work on them; the list is asked again after this long. */
const listStaleMs = 60_000;

/**
 * Pull requests view: the open pull requests of the repository on github.com, most recently updated first, and the
 * selected one (`?number=`) with its reviews and checks. Shows why when there is nothing to show.
 */
export function PullRequestsView() {
  const { repoId = '' } = useParams();
  const [search, setSearch] = useSearchParams();
  const gitHub = useGitHub(repoId);
  const pullRequests = useQuery({
    queryKey: queryKeys.gitHubPullRequests(repoId),
    queryFn: () => fetchPullRequests(repoId),
    staleTime: listStaleMs,
    retry: false,
    refetchOnWindowFocus: false,
  });
  const now = useNow();
  const number = Number(search.get('number'));
  const selected = pullRequests.data?.find((pullRequest) => pullRequest.number === number) ?? null;
  const list = useRef<HTMLDivElement>(null);
  useViewList(list, (pullRequests.data?.length ?? 0) > 0);
  const [active, setActive] = useState<number | null>(null);

  const select = (pullRequest: PullRequestSummary) => {
    setActive(pullRequest.number);
    setSearch(
      (previous) => {
        const next = new URLSearchParams(previous);
        next.set('number', String(pullRequest.number));
        return next;
      },
      { replace: true },
    );
  };

  const onKeyDown = (event: KeyboardEvent) => {
    const items = pullRequests.data ?? [];
    const current = items.findIndex((pullRequest) => pullRequest.number === (active ?? selected?.number));
    const target = listMoveTarget(event, current, items.length);
    const pullRequest = target === null ? undefined : items[target];
    if (pullRequest !== undefined) {
      event.preventDefault();
      select(pullRequest);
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
            detail={pullRequests.data === undefined ? undefined : `${String(pullRequests.data.length)} open`}
          >
            <button
              type="button"
              className="rounded-ui border border-border px-2 hover:bg-hover disabled:text-muted"
              disabled={pullRequests.isFetching}
              onClick={() => {
                void pullRequests.refetch();
              }}
            >
              Refresh
            </button>
          </PaneHeader>
          {gitHub.failure !== null && <DismissibleError error={gitHub.failure} onDismiss={gitHub.dismiss} />}
          {pullRequests.error !== null && <GitHubNotice error={pullRequests.error} />}
          {pullRequests.data?.length === 0 && <p className="p-pad text-muted">No open pull requests.</p>}
          {pullRequests.data !== undefined && pullRequests.data.length > 0 && (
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
              {pullRequests.data.map((pullRequest) => {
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
                      select(pullRequest);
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
        selected === null ? (
          <div className="flex flex-1 items-center justify-center bg-bg text-muted">
            Select a pull request to see its reviews and checks.
          </div>
        ) : (
          <PullRequestDetailPane
            key={selected.number}
            repoId={repoId}
            summary={selected}
            onOpenPage={gitHub.openPage}
          />
        )
      }
    />
  );
}
