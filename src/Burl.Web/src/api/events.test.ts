import { describe, expect, it } from 'vitest';
import { isStaleAfter } from './events';
import { queryKeys } from './queryKeys';

describe('isStaleAfter', () => {
  const keys = {
    status: queryKeys.status('r1'),
    sharedIndex: queryKeys.sharedIndex('r1'),
    untracked: queryKeys.untracked('r1', 'scratch/'),
    trackedFiles: queryKeys.trackedFiles('r1'),
    file: queryKeys.file('r1', 'HEAD', 'a.txt', false, null),
    hunks: queryKeys.hunks('r1', 'HEAD', 'index', 'a.txt', null, 'None', false),
  };

  it('marks the working-tree queries stale after a status change', () => {
    for (const key of Object.values(keys)) {
      expect(isStaleAfter('status-changed', 'r1', key)).toBe(true);
    }
  });

  it('marks every query of the repository stale after a refs or HEAD change', () => {
    const refs = ['repo', 'r1', 'refs'];
    expect(isStaleAfter('status-changed', 'r1', refs)).toBe(false);
    expect(isStaleAfter('refs-changed', 'r1', refs)).toBe(true);
    expect(isStaleAfter('head-changed', 'r1', refs)).toBe(true);
    expect(isStaleAfter('head-changed', 'r1', keys.file)).toBe(true);
  });

  it('leaves other repositories and app queries alone', () => {
    expect(isStaleAfter('head-changed', 'r2', keys.status)).toBe(false);
    expect(isStaleAfter('head-changed', 'r1', queryKeys.settings)).toBe(false);
    expect(isStaleAfter('head-changed', 'r1', queryKeys.repositories)).toBe(false);
  });
});
