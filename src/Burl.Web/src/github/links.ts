import type { GitHubIssue, GitHubRepository } from '../api/github';
import { ApiError } from '../api/problem';

function encodePath(path: string): string {
  return path.split('/').map(encodeURIComponent).join('/');
}

/** The page of a commit. */
export function commitUrl(repository: GitHubRepository, commit: string): string {
  return `${repository.url}/commit/${commit}`;
}

/** The page of a file at a commit, scrolled to a line when one is given. */
export function fileUrl(repository: GitHubRepository, commit: string, path: string, line?: number): string {
  return `${repository.url}/blob/${commit}/${encodePath(path)}${line === undefined ? '' : `#L${String(line)}`}`;
}

/** The page of an issue or pull request; GitHub redirects an issue number that is a pull request. */
export function issueUrl(repository: GitHubRepository, issue: number): string {
  return `${repository.url}/issues/${String(issue)}`;
}

/**
 * A part of a commit message that starts at offset `start`: plain text, or a reference to an issue or pull request
 * (`#123`, `GH-123`).
 */
export type MessagePart =
  | { kind: 'text'; start: number; text: string }
  | { kind: 'issue'; start: number; text: string; issue: number };

/**
 * Splits a commit message at its issue references. A reference starts the text or follows a character that is not a
 * letter, digit, `/`, `&` or another `#` (so URLs, HTML entities and `owner/repo#1` stay text) and ends at a non-word
 * character.
 */
export function messageParts(message: string): MessagePart[] {
  const parts: MessagePart[] = [];
  const pattern = /(?<![\w/&#-])(?:#|GH-)([1-9]\d{0,9})(?!\w)/g;
  let last = 0;
  for (const match of message.matchAll(pattern)) {
    if (match.index > last) {
      parts.push({ kind: 'text', start: last, text: message.slice(last, match.index) });
    }
    parts.push({ kind: 'issue', start: match.index, text: match[0], issue: Number(match[1]) });
    last = match.index + match[0].length;
  }
  if (last < message.length) {
    parts.push({ kind: 'text', start: last, text: message.slice(last) });
  }
  return parts;
}

const stateLabels: Record<GitHubIssue['state'], string> = {
  Open: 'open',
  Closed: 'closed',
  Merged: 'merged',
};

/** "#12 Crash on start (closed issue)"; without the details, what opening it does. */
export function issueTooltip(text: string, issue: GitHubIssue | undefined, error: Error | null): string {
  if (issue !== undefined) {
    const kind = issue.isPullRequest ? 'pull request' : 'issue';
    const state = issue.isDraft && issue.state === 'Open' ? 'draft' : stateLabels[issue.state];
    return `${text} ${issue.title} (${state} ${kind})`;
  }
  if (error instanceof ApiError && error.kind === 'github-issue-not-found') {
    return `${text} does not exist on GitHub`;
  }
  return `Open ${text} on GitHub`;
}
