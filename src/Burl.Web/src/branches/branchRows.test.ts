import { describe, expect, it } from 'vitest';
import type { Submodule, Worktree } from '../api/branches';
import type { GitRef } from '../api/history';
import { testTip } from '../test/refs';
import { branchRows, copyTextOf, shortBranch } from './branchRows';

function ref(kind: GitRef['kind'], name: string): GitRef {
  const prefix = { Branch: 'refs/heads/', RemoteBranch: 'refs/remotes/', Tag: 'refs/tags/' }[kind];
  return { kind, name, fullName: prefix + name, commit: 'a'.repeat(40), isHead: false, tip: testTip };
}

const worktree: Worktree = {
  path: '/work/app-feature',
  head: 'b'.repeat(40),
  branch: 'refs/heads/feature/login',
  isMain: false,
  isBare: false,
  isDetached: false,
  isLocked: false,
  lockReason: null,
  isPrunable: false,
  isCurrent: false,
};

const submodule: Submodule = {
  path: 'libs/parser',
  commit: 'c'.repeat(40),
  state: 'UpToDate',
  description: 'v1.0',
};

const refs = [
  ref('Branch', 'main'),
  ref('Branch', 'feature/login'),
  ref('RemoteBranch', 'origin/main'),
  ref('Tag', 'v1.0'),
];

function shape(rows: ReturnType<typeof branchRows>): string[] {
  return rows.map((row) => {
    switch (row.kind) {
      case 'section':
        return `${row.label} ${String(row.count)}${row.collapsed ? ' (collapsed)' : ''}`;
      case 'ref':
        return row.ref.name;
      case 'worktree':
        return row.worktree.path;
      case 'submodule':
        return row.submodule.path;
    }
  });
}

describe('branchRows', () => {
  it('lists refs by kind, then worktrees and submodules, each under its section', () => {
    expect(shape(branchRows(refs, [worktree], [submodule], '', new Set()))).toEqual([
      'Local branches 2',
      'main',
      'feature/login',
      'Remote branches 1',
      'origin/main',
      'Tags 1',
      'v1.0',
      'Worktrees 1',
      '/work/app-feature',
      'Submodules 1',
      'libs/parser',
    ]);
  });

  it('lists the tags from the newest commit to the oldest, and those of one commit by name', () => {
    const tags = ['2025-03-01', '2025-05-01', '2025-04-01', '2025-05-01'].map((day, index) => ({
      ...ref('Tag', ['v1.0', 'v1.2', 'v1.1', 'latest'][index] ?? ''),
      tip: { ...testTip, committedAt: `${day}T09:00:00Z` },
    }));

    expect(shape(branchRows(tags, [], [], '', new Set()))).toEqual([
      'Tags 4',
      'latest',
      'v1.2',
      'v1.1',
      'v1.0',
    ]);
  });

  it('leaves out empty sections and keeps a collapsed section without its rows', () => {
    expect(shape(branchRows(refs.slice(0, 2), [], [], '', new Set(['local'])))).toEqual([
      'Local branches 2 (collapsed)',
    ]);
  });

  it('filters names, worktree paths and branches, and submodule paths, ignoring case', () => {
    expect(shape(branchRows(refs, [worktree], [submodule], 'LOGIN', new Set()))).toEqual([
      'Local branches 1',
      'feature/login',
      'Worktrees 1',
      '/work/app-feature',
    ]);
    expect(shape(branchRows(refs, [worktree], [submodule], 'parser', new Set()))).toEqual([
      'Submodules 1',
      'libs/parser',
    ]);
  });
});

describe('shortBranch', () => {
  it('strips refs/heads/ only', () => {
    expect(shortBranch('refs/heads/feature/x')).toBe('feature/x');
    expect(shortBranch('refs/remotes/origin/x')).toBe('refs/remotes/origin/x');
  });
});

describe('copyTextOf', () => {
  it('copies ref names, worktree paths and submodule paths, and nothing of a section', () => {
    const rows = branchRows([ref('Branch', 'feature/login')], [worktree], [submodule], '', new Set());

    expect(rows.map(copyTextOf)).toEqual([
      null,
      'feature/login',
      null,
      '/work/app-feature',
      null,
      'libs/parser',
    ]);
  });
});
