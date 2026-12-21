import type { RefTip } from '../api/history';

/** The last commit of a ref in tests that do not look at it. */
export const testTip: RefTip = {
  subject: 'Example commit',
  authorName: 'Alice Example',
  committedAt: '2024-01-15T09:00:00Z',
};
