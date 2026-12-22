import type { DarkTheme, ThemePreference } from '../api/settings';

/**
 * Applies the theme to `<html>`: `data-theme` forces a scheme, its absence lets the OS decide (tokens.css);
 * `data-dark-theme` picks the colours of the dark scheme, its absence keeps Graphite (slate.css).
 */
export function applyTheme(
  theme: ThemePreference,
  darkTheme: DarkTheme,
  root: HTMLElement = document.documentElement,
): void {
  if (theme === 'System') {
    delete root.dataset['theme'];
  } else {
    root.dataset['theme'] = theme === 'Dark' ? 'dark' : 'light';
  }
  if (darkTheme === 'Graphite') {
    delete root.dataset['darkTheme'];
  } else {
    root.dataset['darkTheme'] = 'slate';
  }
}

const cycle: Record<ThemePreference, ThemePreference> = { System: 'Light', Light: 'Dark', Dark: 'System' };

export function nextTheme(theme: ThemePreference): ThemePreference {
  return cycle[theme];
}
