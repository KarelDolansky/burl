import { visibleText } from '../ui/visibleText';
import { commitCount } from './commitCount';

/** The newest commits of a longer list, as the API gives them. */
export interface ListedCommits {
  count: number;
  /** Newest first. */
  latest: readonly { id: string; author: string; subject: string }[];
}

/** Commits in a dialog, one per line, with the number of those that are not listed. */
export function CommitLines({ commits, label }: { commits: ListedCommits; label: string }) {
  const more = commits.count - commits.latest.length;
  return (
    <ul className="max-h-60 overflow-auto" aria-label={label}>
      {commits.latest.map((commit) => (
        <li key={commit.id} className="flex gap-2">
          <span className="shrink-0 font-mono text-small text-muted">{commit.id.slice(0, 7)}</span>
          <span className="min-w-0 flex-1 truncate">{visibleText(commit.subject)}</span>
          <span className="max-w-[40%] shrink-0 truncate text-muted">{visibleText(commit.author)}</span>
        </li>
      ))}
      {more > 0 && <li className="text-muted">and {commitCount(more)} before</li>}
    </ul>
  );
}
