import { useSyncExternalStore } from 'react';
import { isAccent, type Accent, type ColorScheme, type ThemeName } from '../theme/tokens';

/** The colours in effect. */
export interface Appearance {
  theme: ThemeName;
  /** Has no effect in the high-contrast themes. */
  accent: Accent;
}

const query = '(prefers-color-scheme: dark)';

/** The colour scheme in effect: `data-theme` on `<html>` when set, otherwise the operating system's. */
function currentScheme(): ColorScheme {
  const forced = document.documentElement.dataset['theme'];
  if (forced === 'light' || forced === 'dark') {
    return forced;
  }
  return window.matchMedia(query).matches ? 'dark' : 'light';
}

let current: Appearance = { theme: 'light', accent: 'blue' };

/** The same object until the appearance changes, as useSyncExternalStore needs. */
function currentAppearance(): Appearance {
  const { darkTheme, contrast, accent: named } = document.documentElement.dataset;
  const scheme = currentScheme();
  const theme: ThemeName =
    contrast === 'high'
      ? `${scheme}-contrast`
      : scheme === 'dark' && darkTheme === 'slate'
        ? 'slate'
        : scheme;
  const accent = isAccent(named) ? named : 'blue';
  if (theme !== current.theme || accent !== current.accent) {
    current = { theme, accent };
  }
  return current;
}

function subscribe(onChange: () => void): () => void {
  const media = window.matchMedia(query);
  media.addEventListener('change', onChange);
  const observer = new MutationObserver(onChange);
  observer.observe(document.documentElement, {
    attributes: true,
    attributeFilter: ['data-theme', 'data-dark-theme', 'data-contrast', 'data-accent'],
  });
  return () => {
    media.removeEventListener('change', onChange);
    observer.disconnect();
  };
}

/** The colours in effect, as the data attributes on `<html>` and the operating system set them. */
export function useAppearance(): Appearance {
  return useSyncExternalStore(subscribe, currentAppearance);
}
