import { describe, expect, it } from 'vitest';
import { ApiError } from '../api/problem';
import { publishedOn } from './publishedOn';

describe('publishedOn', () => {
  const failure = (type: string, extensions: object = {}) =>
    new ApiError('Undo', 409, { type: `https://example.test/problems/${type}`, ...extensions });

  it('names the remote branch and says whether git can read it', () => {
    expect(
      publishedOn(failure('commit-published', { remoteBranch: 'origin/main', isUnreadable: false })),
    ).toEqual({
      remoteBranch: 'origin/main',
      isUnreadable: false,
    });
    expect(
      publishedOn(failure('commit-published', { remoteBranch: 'origin/main', isUnreadable: true })),
    ).toEqual({
      remoteBranch: 'origin/main',
      isUnreadable: true,
    });
  });

  it('is null for another failure', () => {
    expect(publishedOn(failure('head-moved'))).toBeNull();
    expect(publishedOn(new Error('Network'))).toBeNull();
  });
});
