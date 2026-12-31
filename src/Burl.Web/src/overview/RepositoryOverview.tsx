import { useQuery } from '@tanstack/react-query';
import { useId, useMemo } from 'react';
import { Link } from 'react-router';
import { fetchStashes } from '../api/branches';
import { fetchLog, fetchTracking } from '../api/history';
import { queryKeys } from '../api/queryKeys';
import { useRefs } from '../app/useRefs';
import { StatusError } from '../app/StatusError';
import { useRepositoryStatus } from '../app/useRepositoryStatus';
import { absoluteTime, relativeTime } from '../history/relativeTime';
import { TrackingBadge } from '../history/TrackingBadge';
import { useNow } from '../ui/useNow';
import { changesText, recentBranches, upstreamText } from './overviewData';
import { visibleText } from '../ui/visibleText';

const shownRows = 5;
const recentCommits = { ref: ['HEAD'], take: shownRows };

function Section({
  title,
  more,
  children,
}: {
  title: string;
  /** Link to the view with everything. */
  more?: { label: string; to: string };
  children: React.ReactNode;
}) {
  const id = useId();
  return (
    <section aria-labelledby={id} className="flex flex-col gap-1">
      <div className="flex items-baseline gap-2 px-pad text-small">
        <h2 id={id} className="text-ui font-semibold">
          {title}
        </h2>
        <span className="flex-1" />
        {more !== undefined && (
          <Link to={more.to} className="text-muted hover:text-text hover:underline">
            {more.label}
          </Link>
        )}
      </div>
      {children}
    </section>
  );
}

function Rows({ children }: { children: React.ReactNode }) {
  return <ul className="overflow-hidden rounded-ui border border-border bg-panel">{children}</ul>;
}

function Row({ to, title, children }: { to: string; title?: string; children: React.ReactNode }) {
  return (
    <li>
      <Link to={to} title={title} className="flex h-row items-center gap-2 px-pad hover:bg-hover">
        {children}
      </Link>
    </li>
  );
}

function Age({ date, now }: { date: string; now: Date }) {
  const time = new Date(date);
  return (
    <span className="shrink-0 text-muted" title={absoluteTime(time)}>
      {relativeTime(time, now)}
    </span>
  );
}

/**
 * What the repository looks like now, shown where a view has nothing selected: the branch against its upstream, the
 * changes of the working tree and the last commits unless the view lists them itself, the branches with the newest
 * commits and the newest stashes. Every row opens its view. The view that shows the last commits here is the one with the
 * changes, which says itself why it has none.
 */
export function RepositoryOverview({
  repoId,
  showChanges = false,
  showCommits = false,
  hint,
}: {
  repoId: string;
  showChanges?: boolean;
  showCommits?: boolean;
  /** What selecting something in the list does. */
  hint: string | null;
}) {
  const status = useRepositoryStatus(repoId);
  const hasCommits = (status.data?.branch.commit ?? null) !== null;
  const log = useQuery({
    queryKey: queryKeys.log(repoId, recentCommits),
    queryFn: ({ signal }) => fetchLog(repoId, recentCommits, signal),
    enabled: showCommits && hasCommits,
  });
  const refs = useRefs(repoId);
  const stashes = useQuery({
    queryKey: queryKeys.stashes(repoId),
    queryFn: ({ signal }) => fetchStashes(repoId, signal),
  });
  const branches = useMemo(() => recentBranches(refs.data ?? [], shownRows), [refs.data]);
  const tracked = useMemo(
    () => branches.filter((branch) => (branch.upstream ?? null) !== null).map((branch) => branch.fullName),
    [branches],
  );
  const tracking = useQuery({
    queryKey: queryKeys.tracking(repoId, tracked),
    queryFn: ({ signal }) => fetchTracking(repoId, tracked, signal),
    enabled: tracked.length > 0,
  });
  const now = useNow();
  const error =
    (showCommits ? null : status.error) ?? log.error ?? refs.error ?? stashes.error ?? tracking.error;

  const branch = status.data?.branch;
  const upstream = branch === undefined ? null : upstreamText(branch);
  const commits = log.data?.commits ?? [];
  const newestStashes = stashes.data?.slice(0, shownRows) ?? [];

  return (
    <section aria-label="Overview" className="min-h-0 flex-1 overflow-y-auto bg-bg">
      <div className="mx-auto flex max-w-[52em] flex-col gap-5 px-4 py-6">
        {branch !== undefined && (
          <div className="px-pad">
            <h1 className="text-[1.7em] font-semibold break-words">
              {branch.head !== null
                ? visibleText(branch.head)
                : branch.commit === null
                  ? 'No commits yet'
                  : `Commit ${branch.commit.slice(0, 7)}`}
            </h1>
            {upstream !== null && <p className="text-[1.1em]">{upstream}</p>}
            {!showChanges && status.data !== undefined && (
              <p className="text-[1.1em]">{changesText(status.data.changes)}.</p>
            )}
          </div>
        )}
        {error !== null && <StatusError error={error} />}
        {showChanges && status.data !== undefined && (
          <Section title="Working tree">
            <Rows>
              <Row to={`/repo/${repoId}/changes`}>{changesText(status.data.changes)}</Row>
            </Rows>
          </Section>
        )}
        {showCommits && commits.length > 0 && (
          <Section title="Last commits" more={{ label: 'All commits', to: `/repo/${repoId}/history` }}>
            <Rows>
              {commits.map((commit) => (
                <Row
                  key={commit.id}
                  to={`/repo/${repoId}/history?${new URLSearchParams({ commit: commit.id }).toString()}`}
                  title={commit.subject}
                >
                  <span className="shrink-0 font-mono text-small text-muted">{commit.id.slice(0, 7)}</span>
                  <span className="min-w-0 flex-1 truncate">{commit.subject}</span>
                  <span className="max-w-[10.2em] truncate text-muted">{visibleText(commit.authorName)}</span>
                  <Age date={commit.authorDate} now={now} />
                </Row>
              ))}
            </Rows>
          </Section>
        )}
        {branches.length > 0 && (
          <Section title="Recent branches" more={{ label: 'All branches', to: `/repo/${repoId}/branches` }}>
            <Rows>
              {branches.map((ref) => {
                const state = tracking.data?.find((candidate) => candidate.branch === ref.fullName);
                return (
                  <Row
                    key={ref.fullName}
                    to={`/repo/${repoId}/history?${new URLSearchParams({ ref: ref.fullName }).toString()}`}
                    title={`${visibleText(ref.name)}: ${ref.tip.subject}`}
                  >
                    <span className={`min-w-0 flex-1 truncate ${ref.isHead ? 'font-semibold' : ''}`}>
                      {visibleText(ref.name)}
                    </span>
                    {state !== undefined && (
                      <TrackingBadge
                        ahead={state.ahead}
                        behind={state.behind}
                        gone={state.gone}
                        upstream={state.upstream}
                      />
                    )}
                    <Age date={ref.tip.committedAt} now={now} />
                  </Row>
                );
              })}
            </Rows>
          </Section>
        )}
        {newestStashes.length > 0 && (
          <Section title="Stashes" more={{ label: 'All stashes', to: `/repo/${repoId}/stashes` }}>
            <Rows>
              {newestStashes.map((stash) => (
                <Row
                  key={stash.commit.id}
                  to={`/repo/${repoId}/stashes?${new URLSearchParams({ stash: stash.commit.id }).toString()}`}
                  title={stash.message}
                >
                  <span className="min-w-0 flex-1 truncate">{stash.message}</span>
                  <Age date={stash.commit.authorDate} now={now} />
                </Row>
              ))}
            </Rows>
          </Section>
        )}
        {hint !== null && <p className="px-pad text-muted">{hint}</p>}
      </div>
    </section>
  );
}
