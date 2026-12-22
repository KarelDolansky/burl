import type { CommitChecks } from '../api/github';

/** The mark, its meaning and its colour for each check state. */
export const checkMarks: Record<CommitChecks['state'], { mark: string; label: string; className: string }> = {
  Success: { mark: '✓', label: 'Checks passed', className: 'text-status-ok' },
  Failure: { mark: '✗', label: 'Checks failed', className: 'text-status-fail' },
  Pending: { mark: '●', label: 'Checks running', className: 'text-status-pending' },
};

/** Counts of the checks for a tooltip: "2 passed, 1 failed". */
export function checksSummary(checks: CommitChecks): string {
  const parts = [
    checks.passed > 0 ? `${String(checks.passed)} passed` : null,
    checks.failed > 0 ? `${String(checks.failed)} failed` : null,
    checks.pending > 0 ? `${String(checks.pending)} running` : null,
  ].filter((part) => part !== null);
  return parts.length === 0
    ? checkMarks[checks.state].label
    : `${checkMarks[checks.state].label}: ${parts.join(', ')}`;
}
