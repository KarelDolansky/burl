import { describe, expect, it } from 'vitest';
import type { GitRef } from '../api/history';
import { branchTreeRows, initiallyCollapsed, type BranchTreeRow } from './branchTreeRows';
import { testTip } from '../test/refs';

function ref(kind: GitRef['kind'], name: string, isHead = false): GitRef {
  const prefix = kind === 'Branch' ? 'refs/heads/' : kind === 'RemoteBranch' ? 'refs/remotes/' : 'refs/tags/';
  return { kind, name, fullName: prefix + name, commit: 'a'.repeat(40), isHead, tip: testTip };
}

const refs = [
  ref('Tag', 'v1.0'),
  ref('Branch', 'main', true),
  ref('RemoteBranch', 'upstream/main'),
  ref('Branch', 'feature/login'),
  ref('RemoteBranch', 'origin/main'),
  ref('RemoteBranch', 'origin/feature/login'),
];

function describe_(rows: BranchTreeRow[]): string[] {
  return rows.map((row) =>
    row.kind === 'section'
      ? `${'  '.repeat(row.depth)}${row.collapsed ? '▸' : '▾'} ${row.label} ${String(row.count)}`
      : `${'  '.repeat(row.depth)}${row.favourite ? '★ ' : ''}${row.label}`,
  );
}

describe('branchTreeRows', () => {
  it('lists favourites first, then local, remote by remote and collapsed tags', () => {
    const rows = branchTreeRows(refs, ['refs/heads/main', 'refs/tags/v1.0'], '', initiallyCollapsed);

    expect(describe_(rows)).toEqual([
      '▾ Favourites 2',
      '  ★ main',
      '  ★ v1.0',
      '▾ Local 2',
      '  feature/login',
      '  ★ main',
      '▾ Remote 3',
      '  ▾ origin 2',
      '    feature/login',
      '    main',
      '  ▾ upstream 1',
      '    main',
      '▸ Tags 1',
    ]);
    expect(new Set(rows.map((row) => row.key)).size).toBe(rows.length);
  });

  it('filters by name and opens every section while filtering', () => {
    const rows = branchTreeRows(refs, [], 'LOGIN', new Set(['local', 'remote']));

    expect(describe_(rows)).toEqual([
      '▾ Local 1',
      '  feature/login',
      '▾ Remote 1',
      '  ▾ origin 1',
      '    feature/login',
    ]);
  });

  it('leaves out favourites that no longer exist', () => {
    expect(describe_(branchTreeRows([ref('Branch', 'main')], ['refs/heads/gone'], '', new Set()))).toEqual([
      '▾ Local 1',
      '  main',
    ]);
  });
});
