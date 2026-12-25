import type { ChangeItem } from './changeGroups';

export interface DiffSideSpec {
  rev: string;
  path: string;
  label: string;
}

/** What a selected change compares: the two sides, and whether git or the whole file defines the hunks. */
export interface DiffSpec {
  /** `null` when the file does not exist on that side. */
  old: DiffSideSpec | null;
  new: DiffSideSpec | null;
  /**
   * `git`: hunks from `/diff/hunks` between the two sides. `added`: the whole new side is one added hunk, for
   * files git cannot diff here (untracked files, and staged files before the first commit, when HEAD has no tree).
   */
  hunks: 'git' | 'added';
  /** The sides git compares for `hunks: 'git'` (also when one side lacks the file). */
  from: string;
  to: string;
}

/**
 * The comparison of the Changes view for one item (section 5): staged = HEAD → index, unstaged = index → working
 * tree, untracked = nothing → working tree, conflict = HEAD → working tree (the file with its conflict markers), or
 * its common ancestor → working tree when a side deleted the file, or nothing → working tree when only one has it,
 * revision (`burl diff <rev>`) = that revision → working tree, commit = its first parent → the commit (a root
 * commit adds its files).
 */
export function diffSpec(item: ChangeItem, hasCommits: boolean): DiffSpec {
  const oldPath = item.originalPath ?? item.path;
  const head = { rev: 'HEAD', path: oldPath, label: 'HEAD' };
  const index = (path: string) => ({ rev: 'index', path, label: 'Index' });
  const worktree = { rev: 'worktree', path: item.path, label: 'Working tree' };

  switch (item.group) {
    case 'staged':
      if (!hasCommits) {
        return { old: null, new: index(item.path), hunks: 'added', from: 'HEAD', to: 'index' };
      }
      return {
        old: item.type === 'Added' ? null : head,
        new: item.type === 'Deleted' ? null : index(item.path),
        hunks: 'git',
        from: 'HEAD',
        to: 'index',
      };
    case 'unstaged':
      return {
        old: index(oldPath),
        new: item.type === 'Deleted' ? null : worktree,
        hunks: 'git',
        from: 'index',
        to: 'worktree',
      };
    case 'untracked':
      return { old: null, new: worktree, hunks: 'added', from: 'index', to: 'worktree' };
    case 'revision': {
      const base = item.revision;
      if (base === undefined) {
        throw new Error(`The change ${item.key} has no revision to compare with.`);
      }
      return {
        old: item.type === 'Added' ? null : { rev: base.rev, path: oldPath, label: base.label },
        new: item.type === 'Deleted' ? null : worktree,
        hunks: 'git',
        from: base.rev,
        to: 'worktree',
      };
    }
    case 'commit': {
      const commit = item.commit;
      if (commit === undefined) {
        throw new Error(`The change ${item.key} has no commit.`);
      }
      const changed = { rev: commit.id, path: item.path, label: commit.id.slice(0, 7) };
      if (commit.parent === null) {
        return { old: null, new: changed, hunks: 'added', from: commit.id, to: commit.id };
      }
      return {
        old:
          item.type === 'Added'
            ? null
            : { rev: commit.parent, path: oldPath, label: commit.parent.slice(0, 7) },
        new: item.type === 'Deleted' ? null : changed,
        hunks: 'git',
        from: commit.parent,
        to: commit.id,
      };
    }
    case 'conflicts':
      if (
        item.conflict === 'DeletedByUs' ||
        item.conflict === 'DeletedByThem' ||
        item.conflict === 'BothDeleted'
      ) {
        const ancestor = { rev: 'conflict:base', path: item.path, label: 'Common ancestor' };
        return { old: ancestor, new: worktree, hunks: 'git', from: ancestor.rev, to: 'worktree' };
      }
      if (item.conflict === 'AddedByUs' || item.conflict === 'AddedByThem') {
        return { old: null, new: worktree, hunks: 'added', from: 'HEAD', to: 'worktree' };
      }
      return {
        old: hasCommits ? head : null,
        new: worktree,
        hunks: hasCommits ? 'git' : 'added',
        from: 'HEAD',
        to: 'worktree',
      };
  }
}

/** Both versions of a conflicted file for the merge view, or null when only one side has the file. */
export function conflictSides(item: ChangeItem): { head: DiffSideSpec; incoming: DiffSideSpec } | null {
  return item.conflict === 'BothModified' || item.conflict === 'BothAdded'
    ? {
        head: { rev: 'conflict:head', path: item.path, label: 'HEAD' },
        incoming: { rev: 'conflict:incoming', path: item.path, label: 'Incoming' },
      }
    : null;
}
