import { useSyncExternalStore } from 'react';
import type { ColorScheme, ThemeName } from '../theme/tokens';

const query = '(prefers-color-scheme: dark)';

/** The colour scheme in effect: `data-theme` on `<html>` when set, otherwise the operating system's. */
function currentScheme(): ColorScheme {
  const forced = document.documentElement.dataset['theme'];
  if (forced === 'light' || forced === 'dark') {
    return forced;
  }
  return window.matchMedia(query).matches ? 'dark' : 'light';
}

function currentTheme(): ThemeName {
  if (currentScheme() === 'light') {
    return 'light';
  }
  return document.documentElement.dataset['darkTheme'] === 'slate' ? 'slate' : 'dark';
}

function subscribe(onChange: () => void): () => void {
  const media = window.matchMedia(query);
  media.addEventListener('change', onChange);
  const observer = new MutationObserver(onChange);
  observer.observe(document.documentElement, {
    attributes: true,
    attributeFilter: ['data-theme', 'data-dark-theme'],
  });
  return () => {
    media.removeEventListener('change', onChange);
    observer.disconnect();
  };
}

/** The theme in effect: the light scheme, or the dark scheme in the theme `data-dark-theme` on `<html>` names. */
export function useThemeName(): ThemeName {
  return useSyncExternalStore(subscribe, currentTheme);
}
