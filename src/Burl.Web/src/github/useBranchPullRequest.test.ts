import { describe, expect, it } from 'vitest';
import { gitHubBranchName } from './useBranchPullRequest';

describe('gitHubBranchName', () => {
  it('takes the branch of an upstream on the GitHub remote', () => {
    expect(gitHubBranchName('local-name', 'origin/feature/search', 'origin')).toBe('feature/search');
  });

  it('takes the local name for another upstream or none', () => {
    expect(gitHubBranchName('topic', 'fork/topic', 'origin')).toBe('topic');
    expect(gitHubBranchName('topic', null, 'origin')).toBe('topic');
    expect(gitHubBranchName(null, null, 'origin')).toBeNull();
  });
});
