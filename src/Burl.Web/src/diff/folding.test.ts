import { describe, expect, it, vi } from 'vitest';
import { dropOldFolds, setFolded } from './folding';
import type { monaco } from './monaco';

interface Region {
  startLineNumber: number;
  isCollapsed: boolean;
}

function fakeEditor(regions: Region[], contribution?: unknown) {
  const toggleCollapseState = vi.fn((toggled: Region[]) => {
    for (const region of toggled) {
      region.isCollapsed = !region.isCollapsed;
    }
  });
  const model = {
    regions: { length: regions.length, toRegion: (index: number) => regions[index] },
    getRegionAtLine: (line: number) =>
      regions.find((region) => region.startLineNumber <= line && line < region.startLineNumber + 10) ?? null,
    toggleCollapseState,
  };
  const editor = {
    getModel: () => null,
    getContribution: () => contribution ?? { getFoldingModel: () => Promise.resolve(model) },
  } as unknown as monaco.editor.ICodeEditor;
  return { editor, toggleCollapseState };
}

describe('setFolded', () => {
  it('collapses only the regions that start at the given lines and are expanded', async () => {
    const regions = [
      { startLineNumber: 1, isCollapsed: false },
      { startLineNumber: 20, isCollapsed: true },
      { startLineNumber: 40, isCollapsed: false },
    ];
    const { editor, toggleCollapseState } = fakeEditor(regions);

    await setFolded(
      editor,
      () => [1, 20, 45],
      true,
      () => true,
    );

    expect(toggleCollapseState).toHaveBeenCalledWith([regions[0]]);
    expect(regions.map((region) => region.isCollapsed)).toEqual([true, true, false]);
  });

  it('expands every collapsed region', async () => {
    const regions = [
      { startLineNumber: 1, isCollapsed: true },
      { startLineNumber: 20, isCollapsed: false },
    ];
    const { editor } = fakeEditor(regions);

    await setFolded(editor, 'all', false, () => true);

    expect(regions.map((region) => region.isCollapsed)).toEqual([false, false]);
  });

  it('does nothing when the request is no longer current', async () => {
    const { editor, toggleCollapseState } = fakeEditor([{ startLineNumber: 1, isCollapsed: false }]);

    await setFolded(editor, 'all', true, () => false);

    expect(toggleCollapseState).not.toHaveBeenCalled();
  });

  it('leaves the editor of an outdated request alone, which may be disposed', async () => {
    const { editor } = fakeEditor([], {});

    await expect(setFolded(editor, 'all', true, () => false)).resolves.toBeUndefined();
    await expect(dropOldFolds(editor, () => false)).resolves.toBe(false);
  });

  it('fails clearly when Monaco no longer offers the folding model', async () => {
    const { editor } = fakeEditor([], {});

    await expect(setFolded(editor, 'all', true, () => true)).rejects.toThrow('editor.contrib.folding');
  });
});
