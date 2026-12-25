import { isFolded } from './editorTools';
import { dropOldFolds, setFolded } from './folding';
import { collapsibleRange, monaco, refreshCollapsibleRanges, setCollapsibleRanges } from './monaco';

type Editor = monaco.editor.ICodeEditor;

/** An editor, its model and its collapsible regions: the line that stays visible and the last hidden line. */
export interface CollapseTarget {
  editor: Editor;
  model: monaco.editor.ITextModel;
  regions: { foldStart: number; foldEnd: number }[];
}

function bar(hiddenLines: number): HTMLElement {
  const node = document.createElement('div');
  node.className = 'burl-collapsed-bar';
  node.textContent = `⋯ ${String(hiddenLines)} unchanged ${hiddenLines === 1 ? 'line' : 'lines'}`;
  node.title = 'Show the unchanged lines';
  return node;
}

/**
 * Registers the unchanged regions of each model as folding ranges, folds them and shows an "N unchanged lines" bar
 * under each fold. The bar is anchored to the last hidden line: Monaco hides a view zone whose next line is hidden.
 * The editor's text layer covers view zones, so clicks and hover reach a bar through the editor's mouse events.
 * Clicking a bar (or unfolding in one editor) expands the region in every editor. Regions are given in the same
 * order for every editor, so region `i` is the same stretch of lines on each side. Registering the ranges makes
 * each editor recompute its folding model, and folding waits for that model. The regions move with edits of the text.
 * A region with the cursor in it stays expanded, also when the cursor got there while folding waited: Monaco would
 * move the cursor out. A region that ends after the text is left out: the text and its changes are read separately,
 * so a file that got shorter can arrive before its new changes. Returns the cleanup, which removes the bars and
 * listeners.
 */
export function applyCollapsedRegions(allTargets: CollapseTarget[], enabled: boolean): () => void {
  const fits = (index: number) =>
    allTargets.every(({ model, regions }) => (regions[index]?.foldEnd ?? 0) <= model.getLineCount());
  const targets = allTargets.map((target) => ({
    ...target,
    regions: target.regions.filter((_, index) => fits(index)),
  }));
  let active = true;
  const isActive = () => active;
  const expanded = new Set<number>();
  // A region counts as unfolded by the user only after it was seen folded: folding is asynchronous.
  const seenFolded = targets.map(() => new Set<number>());
  const zones = targets.map(() => new Map<number, string>());
  const subscriptions: monaco.IDisposable[] = [];

  const foldStart = (target: CollapseTarget, index: number) => collapsibleRange(target.model, index)?.start;

  const removeBar = (index: number) => {
    targets.forEach((target, editorIndex) => {
      const zone = zones[editorIndex]?.get(index);
      if (zone !== undefined) {
        target.editor.changeViewZones((accessor) => {
          accessor.removeZone(zone);
        });
        zones[editorIndex]?.delete(index);
      }
    });
  };

  const expand = (index: number) => {
    if (expanded.has(index)) {
      return;
    }
    expanded.add(index);
    removeBar(index);
    for (const target of targets) {
      const start = foldStart(target, index);
      if (start !== undefined && isFolded(target.editor, start)) {
        void setFolded(
          target.editor,
          () => [foldStart(target, index)].filter((line) => line !== undefined),
          false,
          isActive,
        );
      }
    }
  };

  for (const target of targets) {
    setCollapsibleRanges(
      target.model,
      enabled ? target.regions.map((region) => ({ start: region.foldStart, end: region.foldEnd })) : [],
    );
  }

  if (!enabled) {
    for (const target of targets) {
      void setFolded(target.editor, 'all', false, isActive);
    }
    return () => {
      active = false;
    };
  }

  const holdsCursor = (index: number) =>
    targets.some((target) => {
      const range = collapsibleRange(target.model, index);
      return (
        range !== null &&
        (target.editor.getSelections() ?? []).some((selection) =>
          [selection.startLineNumber, selection.endLineNumber].some(
            (line) => line > range.start && line <= range.end,
          ),
        )
      );
    });

  (targets[0]?.regions ?? []).forEach((_, index) => {
    if (holdsCursor(index)) {
      expanded.add(index);
    }
  });

  const fold = async (target: CollapseTarget) => {
    if (await dropOldFolds(target.editor, isActive)) {
      refreshCollapsibleRanges();
    }
    await setFolded(
      target.editor,
      () =>
        target.regions.flatMap((_, index) => {
          if (holdsCursor(index)) {
            expand(index);
          }
          const start = expanded.has(index) ? undefined : foldStart(target, index);
          return start === undefined ? [] : [start];
        }),
      true,
      isActive,
    );
  };

  targets.forEach((target, editorIndex) => {
    void fold(target);
    const bars = new Map<string, { index: number; node: HTMLElement }>();
    target.editor.changeViewZones((accessor) => {
      target.regions.forEach((region, index) => {
        if (expanded.has(index)) {
          return;
        }
        const node = bar(region.foldEnd - region.foldStart);
        const id = accessor.addZone({ afterLineNumber: region.foldEnd, heightInLines: 1, domNode: node });
        zones[editorIndex]?.set(index, id);
        bars.set(id, { index, node });
      });
    });
    const barAt = (mouse: monaco.editor.IEditorMouseEvent) =>
      mouse.target.type === monaco.editor.MouseTargetType.CONTENT_VIEW_ZONE
        ? bars.get(mouse.target.detail.viewZoneId)
        : undefined;
    let hovered: HTMLElement | undefined;
    const hover = (node: HTMLElement | undefined) => {
      if (node !== hovered) {
        hovered?.classList.remove('is-hovered');
        node?.classList.add('is-hovered');
        hovered = node;
      }
    };
    subscriptions.push(
      target.editor.onMouseDown((mouse) => {
        const hit = barAt(mouse);
        if (hit !== undefined && mouse.event.leftButton) {
          mouse.event.preventDefault();
          hover(undefined);
          expand(hit.index);
        }
      }),
      target.editor.onMouseMove((mouse) => {
        hover(barAt(mouse)?.node);
      }),
      target.editor.onMouseLeave(() => {
        hover(undefined);
      }),
    );
    subscriptions.push(
      target.editor.onDidChangeHiddenAreas(() => {
        target.regions.forEach((_, index) => {
          const start = foldStart(target, index);
          if (start === undefined) {
            return;
          }
          if (isFolded(target.editor, start)) {
            seenFolded[editorIndex]?.add(index);
          } else if (seenFolded[editorIndex]?.has(index) === true && !expanded.has(index)) {
            expand(index);
          }
        });
      }),
    );
  });

  return () => {
    active = false;
    subscriptions.forEach((subscription) => {
      subscription.dispose();
    });
    targets.forEach((_, editorIndex) => {
      for (const index of [...(zones[editorIndex]?.keys() ?? [])]) {
        removeBar(index);
      }
    });
  };
}
