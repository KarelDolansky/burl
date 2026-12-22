import { messageParts } from './links';

/** Commit message text whose issue references (`#123`, `GH-123`) open the issue when a handler is given. */
export function CommitMessageText({
  text,
  onOpenIssue,
}: {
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
      <button
        key={part.start}
        type="button"
        className="text-accent underline"
        title={`Open ${part.text} on GitHub`}
        onClick={() => {
          onOpenIssue(part.issue);
        }}
      >
        {part.text}
      </button>
    ),
  );
}
