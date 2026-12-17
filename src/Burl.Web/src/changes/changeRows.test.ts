import { describe, expect, it } from 'vitest';
import type { ChangeGroup, ChangeItem } from './changeGroups';
import { flatRows, treeRows, visibleItems, type ChangeRow } from './changeRows';

function file(group: ChangeItem['group'], path: string, extra: Partial<ChangeItem> = {}): ChangeItem {
  return {
    key: `${group}:${path}`,
    group,
    path,
    originalPath: null,
    type: 'Modified',
    isDirectory: false,
    ...extra,
  };
}

function describeRows(rows: ChangeRow[]): string[] {
  return rows.map((row) => {
    const pad = (depth: number) => '  '.repeat(depth);
    switch (row.kind) {
      case 'group':
        return `[${row.group.label}]`;
      case 'directory':
        return `${pad(row.depth)}${row.collapsed ? '+' : '-'} ${row.name}/ (${String(row.count)})`;
      default:
        return `${pad(row.depth)}${row.name}${row.detail === '' ? '' : ` · ${row.detail}`}`;
    }
  });
}

const unstaged: ChangeGroup = {
  id: 'unstaged',
  label: 'Unstaged',
  items: [
    file('unstaged', 'README.md'),
    file('unstaged', 'src/app.ts'),
    file('unstaged', 'src/diff/view.ts'),
    file('unstaged', 'src/diff/nav.ts'),
    file('unstaged', 'docs/guide/start/intro.md'),
    file('unstaged', 'src/new.ts', { originalPath: 'src/old.ts', type: 'Renamed' }),
  ],
};

describe('flatRows', () => {
  it('keeps git order with the directory beside each name', () => {
    expect(describeRows(flatRows([unstaged]))).toEqual([
      '[Unstaged]',
      'README.md',
      'app.ts · src',
      'view.ts · src/diff',
      'nav.ts · src/diff',
      'intro.md · docs/guide/start',
      'new.ts · ← src/old.ts',
    ]);
  });
});

describe('treeRows', () => {
  it('nests paths under directories, directories first, and joins single-child chains', () => {
    expect(describeRows(treeRows([unstaged], new Set()))).toEqual([
      '[Unstaged]',
      '- docs/guide/start/ (1)',
      '  intro.md',
      '- src/ (4)',
      '  - diff/ (2)',
      '    nav.ts',
      '    view.ts',
      '  app.ts',
      '  new.ts · ← src/old.ts',
      'README.md',
    ]);
  });

  it('hides the contents of a collapsed directory and skips them in the visible order', () => {
    const rows = treeRows([unstaged], new Set(['unstaged:dir:src/diff']));

    expect(describeRows(rows)).toContain('  + diff/ (2)');
    expect(visibleItems(rows).map((item) => item.path)).toEqual([
      'docs/guide/start/intro.md',
      'src/app.ts',
      'src/new.ts',
      'README.md',
    ]);
  });

  it('keeps collapsing separate per group', () => {
    const staged: ChangeGroup = { id: 'staged', label: 'Staged', items: [file('staged', 'src/app.ts')] };

    const rows = treeRows([staged, unstaged], new Set(['staged:dir:src']));

    expect(describeRows(rows).slice(0, 4)).toEqual([
      '[Staged]',
      '+ src/ (1)',
      '[Unstaged]',
      '- docs/guide/start/ (1)',
    ]);
  });

  it('lists the files of an expanded untracked directory one level under it', () => {
    const untracked: ChangeGroup = {
      id: 'untracked',
      label: 'Untracked',
      items: [
        file('untracked', 'scratch/', { type: 'Untracked', isDirectory: true }),
        file('untracked', 'scratch/todo.txt', { type: 'Untracked', parent: 'scratch/' }),
        file('untracked', 'scratch/more/idea.txt', { type: 'Untracked', parent: 'scratch/' }),
      ],
    };

    expect(describeRows(treeRows([untracked], new Set()))).toEqual([
      '[Untracked]',
      'scratch',
      '  todo.txt',
      '  idea.txt · more',
    ]);
  });
});
