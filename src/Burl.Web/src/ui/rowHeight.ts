import type { Virtualizer } from '@tanstack/react-virtual';
import { useEffect } from 'react';
import { defaultUiFontSize, uiMetrics } from '../app/uiMetrics';
import { usePreferences } from '../app/usePreferences';

/** The height of a list row (`--row-h`) in the density and font size of the UI. */
export function useRowHeight(): number {
  const { preferences } = usePreferences();
  return uiMetrics(preferences?.density ?? 'Compact', preferences?.uiFontSize ?? defaultUiFontSize).rowHeight;
}

/** Lays a virtual list out again when its row height changes; the virtualizer keeps the sizes it estimated. */
export function useRemeasure(virtualizer: Virtualizer<HTMLDivElement, Element>, rowHeight: number): void {
  useEffect(() => {
    virtualizer.measure();
  }, [virtualizer, rowHeight]);
}
