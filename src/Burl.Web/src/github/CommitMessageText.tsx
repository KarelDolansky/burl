import { useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { fetchGitHubIssue } from '../api/github';
import { queryKeys } from '../api/queryKeys';
import { issueTooltip, messageParts } from './links';

/** Issue titles change rarely; one is asked again after this long. */
const issueStaleMs = 5 * 60_000;

/**
 * Commit message text whose issue references (`#123`, `GH-123`) open the issue when a handler is given. Pointing at a
 * reference loads the issue's title and state for its tooltip.
 */
export function CommitMessageText({
  repoId,
  text,
  onOpenIssue,
}: {
  repoId: string;
  text: string;
  onOpenIssue: ((issue: number) => void) | null;
}) {
  if (onOpenIssue === null) {
    return text;
  }
  return messageParts(text).map((part) =>
    part.kind === 'text' ? (
      <span key={part.start}>{part.text}</span>
    ) : (
      <IssueReference
        key={part.start}
        repoId={repoId}
        text={part.text}
        issue={part.issue}
        onOpen={onOpenIssue}
      />
    ),
  );
}

function IssueReference({
  repoId,
  text,
  issue,
  onOpen,
}: {
  repoId: string;
  text: string;
  issue: number;
  onOpen: (issue: number) => void;
}) {
  const [pointed, setPointed] = useState(false);
  const details = useQuery({
    queryKey: queryKeys.gitHubIssue(repoId, issue),
    queryFn: () => fetchGitHubIssue(repoId, issue),
    enabled: pointed,
    staleTime: issueStaleMs,
    retry: false,
  });
  const point = () => {
    setPointed(true);
  };
  return (
    <button
      type="button"
      className="text-accent underline"
      title={issueTooltip(text, details.data, details.error)}
      onMouseEnter={point}
      onFocus={point}
      onClick={() => {
        onOpen(issue);
      }}
    >
      {text}
    </button>
  );
}
