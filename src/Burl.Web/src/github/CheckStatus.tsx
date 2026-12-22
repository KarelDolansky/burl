import type { CommitChecks } from '../api/github';
import { checkMarks, checksSummary } from './checks';

/** ✓ ✗ ● for a commit's checks on GitHub; opens the run to look at. */
export function CheckStatus({ checks, onOpen }: { checks: CommitChecks; onOpen: (url: string) => void }) {
  const { mark, className } = checkMarks[checks.state];
  const summary = checksSummary(checks);
  return (
    <button
      type="button"
      tabIndex={-1}
      aria-label={summary}
      title={`${summary}. Open on GitHub`}
      className={`w-4 shrink-0 text-center leading-none ${className} hover:opacity-70`}
      onClick={(event) => {
        event.stopPropagation();
        onOpen(checks.url);
      }}
    >
      {mark}
    </button>
  );
}
