import { describe, expect, it } from 'vitest';
import { checksSummary } from './checks';
import { visibleChunks } from './useCommitChecks';

const checks = { commit: 'a'.repeat(40), url: 'https://github.com/example-org/app/actions/runs/1' };

describe('checks', () => {
  it('counts the checks in the summary', () => {
    expect(checksSummary({ ...checks, state: 'Failure', passed: 2, failed: 1, pending: 0 })).toBe(
      'Checks failed: 2 passed, 1 failed',
    );
    expect(checksSummary({ ...checks, state: 'Pending', passed: 0, failed: 0, pending: 3 })).toBe(
      'Checks running: 3 running',
    );
    expect(checksSummary({ ...checks, state: 'Success', passed: 0, failed: 0, pending: 0 })).toBe(
      'Checks passed',
    );
  });

  it('asks about the chunks of fifty commits the visible rows fall in', () => {
    expect(visibleChunks(0, 30, 200)).toEqual([0]);
    expect(visibleChunks(40, 60, 200)).toEqual([0, 1]);
    expect(visibleChunks(120, 180, 130)).toEqual([2]);
    expect(visibleChunks(0, -1, 0)).toEqual([]);
  });
});
