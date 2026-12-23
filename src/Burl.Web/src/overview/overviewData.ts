import type { GitRef } from '../api/history';
import type { RepositorySummary } from '../api/repositories';

/** The local branches with the newest commits, newest first. */
export function recentBranches(refs: readonly GitRef[], count: number): GitRef[] {
  return refs
    .filter((ref) => ref.kind === 'Branch')
    .map((ref) => ({ ref, time: Date.parse(ref.tip.committedAt) }))
    .sort((a, b) => b.time - a.time || a.ref.name.localeCompare(b.ref.name))
    .slice(0, count)
    .map(({ ref }) => ref);
}

function commits(count: number): string {
  return `${String(count)} ${count === 1 ? 'commit' : 'commits'}`;
}

/** Where the checked-out branch stands against its upstream, in words; null before the first commit. */
export function upstreamText(branch: RepositorySummary['branch']): string | null {
  const { commit, head, upstream, ahead, behind } = branch;
  if (commit === null) {
    return null;
  }
  if (head === null) {
    return 'No branch is checked out.';
  }
  if (upstream === null) {
    return 'The branch has no upstream yet.';
  }
  if (ahead === null || behind === null) {
    return `The upstream ${upstream} no longer exists.`;
  }
  if (ahead === 0 && behind === 0) {
    return `Up to date with ${upstream}.`;
  }
  const parts = [
    ...(ahead > 0 ? [`${commits(ahead)} to push`] : []),
    ...(behind > 0 ? [`${commits(behind)} to pull`] : []),
  ];
  return `${parts.join(' and ')} (${upstream}).`;
}

/** The changes of the working tree in words, for example `2 staged, 1 untracked`. */
export function changesText({
  staged,
  unstaged,
  untracked,
  conflicted,
}: RepositorySummary['changes']): string {
  const parts = [
    { count: conflicted, label: 'conflicted' },
    { count: staged, label: 'staged' },
    { count: unstaged, label: 'unstaged' },
    { count: untracked, label: 'untracked' },
  ].filter((part) => part.count > 0);
  return parts.length === 0
    ? 'No changes'
    : parts.map((part) => `${String(part.count)} ${part.label}`).join(', ');
}
