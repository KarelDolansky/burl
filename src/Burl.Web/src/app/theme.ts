import type { ThemePreference } from '../api/settings';

/** Applies the theme to `<html>`: `data-theme` forces a scheme, its absence lets the OS decide (tokens.css). */
export function applyTheme(theme: ThemePreference, root: HTMLElement = document.documentElement): void {
  if (theme === 'System') {
    delete root.dataset['theme'];
  } else {
    root.dataset['theme'] = theme === 'Dark' ? 'dark' : 'light';
  }
}

const cycle: Record<ThemePreference, ThemePreference> = { System: 'Light', Light: 'Dark', Dark: 'System' };

export function nextTheme(theme: ThemePreference): ThemePreference {
  return cycle[theme];
}
