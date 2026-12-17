import { isFolded } from './editorTools';
import { setFolded } from './folding';
import { monaco, setCollapsibleRanges } from './monaco';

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
 * each editor recompute its folding model, and folding waits for that model. Returns the cleanup, which
 * removes the bars and listeners.
 */
export function applyCollapsedRegions(targets: CollapseTarget[], enabled: boolean): () => void {
  let active = true;
  const isActive = () => active;
  const expanded = new Set<number>();
  // A region counts as unfolded by the user only after it was seen folded: folding is asynchronous.
  const seenFolded = targets.map(() => new Set<number>());
  const zones = targets.map(() => new Map<number, string>());
  const subscriptions: monaco.IDisposable[] = [];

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
      const region = target.regions[index];
      if (region !== undefined && isFolded(target.editor, region.foldStart)) {
        void setFolded(target.editor, [region.foldStart], false, isActive);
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

  targets.forEach((target, editorIndex) => {
    void setFolded(
      target.editor,
      target.regions.map((region) => region.foldStart),
      true,
      isActive,
    );
    const bars = new Map<string, { index: number; node: HTMLElement }>();
    target.editor.changeViewZones((accessor) => {
      target.regions.forEach((region, index) => {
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
        target.regions.forEach((region, index) => {
          if (isFolded(target.editor, region.foldStart)) {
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
