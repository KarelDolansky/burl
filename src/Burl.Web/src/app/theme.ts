import type { Preferences, ThemePreference } from '../api/settings';
import type { Accent } from '../theme/tokens';
import { uiMetrics } from './uiMetrics';

export type AppearancePreferences = Pick<
  Preferences,
  'theme' | 'darkTheme' | 'contrast' | 'accentColor' | 'density' | 'uiFontSize'
>;

const accentNames: Record<Preferences['accentColor'], Accent> = {
  Blue: 'blue',
  Teal: 'teal',
  Green: 'green',
  Violet: 'violet',
  Orange: 'orange',
  Pink: 'pink',
};

function setData(root: HTMLElement, name: string, value: string | null): void {
  if (value === null) {
    root.removeAttribute(`data-${name}`);
  } else {
    root.setAttribute(`data-${name}`, value);
  }
}

/**
 * Applies the look to `<html>`. `data-theme` forces a scheme, its absence lets the OS decide (tokens.css);
 * `data-dark-theme`, `data-accent` and `data-contrast` pick other colours than the defaults (slate.css, accents.css,
 * contrast.css). The sizes that follow the density and the font size are set as custom properties.
 */
export function applyAppearance(
  preferences: AppearancePreferences,
  systemWantsContrast: boolean,
  root: HTMLElement = document.documentElement,
): void {
  const { theme, darkTheme, contrast, accentColor, density, uiFontSize } = preferences;
  setData(root, 'theme', theme === 'System' ? null : theme === 'Dark' ? 'dark' : 'light');
  setData(root, 'dark-theme', darkTheme === 'Slate' ? 'slate' : null);
  setData(root, 'accent', accentColor === 'Blue' ? null : accentNames[accentColor]);
  setData(
    root,
    'contrast',
    contrast === 'High' || (contrast === 'System' && systemWantsContrast) ? 'high' : null,
  );

  const metrics = uiMetrics(density, uiFontSize);
  const sizes = {
    '--fs-ui': metrics.fontSize,
    '--fs-small': metrics.smallFontSize,
    '--row-h': metrics.rowHeight,
    '--pane-head-h': metrics.paneHeadHeight,
    '--pad': metrics.padding,
  };
  for (const [name, value] of Object.entries(sizes)) {
    root.style.setProperty(name, `${String(value)}px`);
  }
}

const cycle: Record<ThemePreference, ThemePreference> = { System: 'Light', Light: 'Dark', Dark: 'System' };

export function nextTheme(theme: ThemePreference): ThemePreference {
  return cycle[theme];
}
