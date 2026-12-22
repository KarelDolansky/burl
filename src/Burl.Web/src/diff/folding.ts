import type { monaco } from './monaco';

interface FoldingRegion {
  readonly startLineNumber: number;
  readonly isCollapsed: boolean;
}

interface FoldingModel {
  readonly regions: { readonly length: number; toRegion: (index: number) => FoldingRegion };
  getRegionAtLine: (lineNumber: number) => FoldingRegion | null;
  toggleCollapseState: (regions: FoldingRegion[]) => void;
}

interface FoldingContribution {
  getFoldingModel: () => Promise<FoldingModel | null> | null;
}

const foldingContributionId = 'editor.contrib.folding';

function foldingContribution(editor: monaco.editor.ICodeEditor): FoldingContribution {
  const contribution = editor.getContribution(foldingContributionId) as Partial<FoldingContribution> | null;
  if (typeof contribution?.getFoldingModel !== 'function') {
    throw new Error(`Monaco's folding contribution (${foldingContributionId}) is missing or has changed.`);
  }
  return contribution as FoldingContribution;
}

/**
 * Collapses or expands the folding regions that start at `lines` (every region for `'all'`) once the editor's
 * folding model includes the latest ranges; `lines` is asked then, because an edit may have moved them. Monaco has no public API for this; its fold commands reveal the cursor
 * when they complete, which moves a viewport the user scrolled in the meantime. `isCurrent` is checked after the
 * wait, so a request for a model that was replaced meanwhile does nothing.
 */
export async function setFolded(
  editor: monaco.editor.ICodeEditor,
  lines: (() => readonly number[]) | 'all',
  collapsed: boolean,
  isCurrent: () => boolean,
): Promise<void> {
  const model = await foldingContribution(editor).getFoldingModel();
  if (model === null || !isCurrent()) {
    return;
  }
  const regions =
    lines === 'all'
      ? Array.from({ length: model.regions.length }, (_, index) => model.regions.toRegion(index))
      : lines().flatMap((line) => {
          const region = model.getRegionAtLine(line);
          return region?.startLineNumber === line ? [region] : [];
        });
  const toggled = regions.filter((region) => region.isCollapsed !== collapsed);
  if (toggled.length > 0) {
    model.toggleCollapseState(toggled);
  }
}
