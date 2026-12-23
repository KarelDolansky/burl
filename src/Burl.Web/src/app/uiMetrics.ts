import type { Density } from '../api/settings';

export const defaultUiFontSize = 12.5;

/** Sizes of the UI in CSS pixels; `tokens.css` has the values of the defaults. */
export interface UiMetrics {
  fontSize: number;
  smallFontSize: number;
  rowHeight: number;
  paneHeadHeight: number;
  padding: number;
}

const rowPerFont = 1.76;
const smallPerFont = 0.88;
const extra: Record<Density, { row: number; padding: number }> = {
  Compact: { row: 0, padding: 0 },
  Comfortable: { row: 6, padding: 4 },
};

/** Rows and headers grow with the font, and by a fixed step in the comfortable density. */
export function uiMetrics(density: Density, fontSize: number): UiMetrics {
  const rowHeight = Math.round(fontSize * rowPerFont) + extra[density].row;
  return {
    fontSize,
    smallFontSize: Math.round(fontSize * smallPerFont * 10) / 10,
    rowHeight,
    paneHeadHeight: rowHeight + 6,
    padding: 6 + extra[density].padding,
  };
}
