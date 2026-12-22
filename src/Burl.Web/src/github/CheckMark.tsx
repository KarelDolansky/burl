import type { CommitChecks } from '../api/github';
import { checkMarks } from './checks';

/** ✓ ✗ ● for a check state, with its meaning for assistive technology. */
export function CheckMark({ state }: { state: CommitChecks['state'] }) {
  const { mark, label, className } = checkMarks[state];
  return (
    <span role="img" aria-label={label} title={label} className={`w-4 shrink-0 text-center ${className}`}>
      {mark}
    </span>
  );
}
