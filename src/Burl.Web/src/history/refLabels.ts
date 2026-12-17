import type { GitRef } from '../api/history';

/** A label next to a commit: a branch, remote branch or tag, or `HEAD` when it is detached. */
export interface RefLabel {
  key: string;
  text: string;
  kind: 'head' | 'branch' | 'remote' | 'tag';
  /** The checked-out branch, or the detached HEAD. */
  current: boolean;
}

const rank: Record<RefLabel['kind'], number> = { head: 0, branch: 1, remote: 2, tag: 3 };

/**
 * Labels by commit id: the checked-out branch (or a detached HEAD) first, then local branches, remote branches and
 * tags, each by name.
 */
export function refLabelsByCommit(
  refs: readonly GitRef[],
  detachedHead: string | null,
): Map<string, RefLabel[]> {
  const byCommit = new Map<string, RefLabel[]>();
  const add = (commit: string, label: RefLabel) => {
    const labels = byCommit.get(commit) ?? [];
    labels.push(label);
    byCommit.set(commit, labels);
  };
  if (detachedHead !== null) {
    add(detachedHead, { key: 'HEAD', text: 'HEAD', kind: 'head', current: true });
  }
  for (const ref of refs) {
    const kind = ref.kind === 'Branch' ? 'branch' : ref.kind === 'RemoteBranch' ? 'remote' : 'tag';
    add(ref.commit, { key: ref.fullName, text: ref.name, kind, current: ref.isHead });
  }
  for (const labels of byCommit.values()) {
    labels.sort(
      (a, b) =>
        Number(b.current) - Number(a.current) || rank[a.kind] - rank[b.kind] || a.text.localeCompare(b.text),
    );
  }
  return byCommit;
}
