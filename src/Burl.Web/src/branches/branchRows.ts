import type { Submodule, Worktree } from '../api/branches';
import type { GitRef, RefKind } from '../api/history';

export type BranchSectionId = 'local' | 'remote' | 'tags' | 'worktrees' | 'submodules';

export type BranchRow =
  | { kind: 'section'; id: BranchSectionId; label: string; count: number; collapsed: boolean }
  | { kind: 'ref'; ref: GitRef }
  | { kind: 'worktree'; worktree: Worktree }
  | { kind: 'submodule'; submodule: Submodule };

const refSections: { id: BranchSectionId; kind: RefKind; label: string }[] = [
  { id: 'local', kind: 'Branch', label: 'Local branches' },
  { id: 'remote', kind: 'RemoteBranch', label: 'Remote branches' },
  { id: 'tags', kind: 'Tag', label: 'Tags' },
];

/** Short name of a full branch ref (`refs/heads/main` → `main`); other refs unchanged. */
export function shortBranch(fullName: string): string {
  return fullName.startsWith('refs/heads/') ? fullName.slice('refs/heads/'.length) : fullName;
}

/** The branches with the newest commits first, those of one time by name. */
export function newestFirst(refs: readonly GitRef[]): GitRef[] {
  return refs
    .map((ref) => ({ ref, time: Date.parse(ref.tip.committedAt) }))
    .sort((a, b) => b.time - a.time || a.ref.name.localeCompare(b.ref.name))
    .map(({ ref }) => ref);
}

function sorted(kind: RefKind, refs: readonly GitRef[]): readonly GitRef[] {
  return kind === 'Tag' ? newestFirst(refs) : refs;
}

/** The local name for a remote branch: its name without the remote (`origin/feature` → `feature`). */
export function localNameOf(remoteBranch: string): string {
  const slash = remoteBranch.indexOf('/');
  return slash < 0 ? remoteBranch : remoteBranch.slice(slash + 1);
}

function section<T>(
  id: BranchSectionId,
  label: string,
  items: readonly T[],
  collapsed: ReadonlySet<string>,
  row: (item: T) => BranchRow,
): BranchRow[] {
  if (items.length === 0) {
    return [];
  }
  const isCollapsed = collapsed.has(id);
  return [
    { kind: 'section', id, label, count: items.length, collapsed: isCollapsed },
    ...(isCollapsed ? [] : items.map(row)),
  ];
}

/**
 * Rows of the Branches view: local branches, remote branches, tags, worktrees and submodules, each under a section
 * row with its count. The filter keeps names, worktree paths and branches, and submodule paths containing the text
 * (case-insensitive); sections without a match are left out.
 */
export function branchRows(
  refs: readonly GitRef[],
  worktrees: readonly Worktree[],
  submodules: readonly Submodule[],
  filter: string,
  collapsed: ReadonlySet<string>,
): BranchRow[] {
  const text = filter.trim().toLowerCase();
  const matches = (...values: (string | null | undefined)[]) =>
    text === '' || values.some((value) => value?.toLowerCase().includes(text) === true);
  return [
    ...refSections.flatMap(({ id, kind, label }) =>
      section(
        id,
        label,
        sorted(
          kind,
          refs.filter((ref) => ref.kind === kind && matches(ref.name)),
        ),
        collapsed,
        (ref) => ({ kind: 'ref', ref }),
      ),
    ),
    ...section(
      'worktrees',
      'Worktrees',
      worktrees.filter((worktree) =>
        matches(worktree.path, worktree.branch === null ? null : shortBranch(worktree.branch)),
      ),
      collapsed,
      (worktree) => ({ kind: 'worktree', worktree }),
    ),
    ...section(
      'submodules',
      'Submodules',
      submodules.filter((submodule) => matches(submodule.path)),
      collapsed,
      (submodule) => ({ kind: 'submodule', submodule }),
    ),
  ];
}

/** What `Ctrl+C` copies from a row: the ref name, the worktree path or the submodule path; nothing for a section. */
export function copyTextOf(row: BranchRow): string | null {
  switch (row.kind) {
    case 'section':
      return null;
    case 'ref':
      return row.ref.name;
    case 'worktree':
      return row.worktree.path;
    case 'submodule':
      return row.submodule.path;
  }
}
