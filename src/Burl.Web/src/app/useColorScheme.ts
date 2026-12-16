import { useSyncExternalStore } from 'react';
import type { ColorScheme } from '../theme/tokens';

const query = '(prefers-color-scheme: dark)';

function current(): ColorScheme {
  const forced = document.documentElement.dataset['theme'];
  if (forced === 'light' || forced === 'dark') {
    return forced;
  }
  return window.matchMedia(query).matches ? 'dark' : 'light';
}

function subscribe(onChange: () => void): () => void {
  const media = window.matchMedia(query);
  media.addEventListener('change', onChange);
  const observer = new MutationObserver(onChange);
  observer.observe(document.documentElement, { attributes: true, attributeFilter: ['data-theme'] });
  return () => {
    media.removeEventListener('change', onChange);
    observer.disconnect();
  };
}

/** The colour scheme in effect: `data-theme` on `<html>` when set, otherwise the operating system's. */
export function useColorScheme(): ColorScheme {
  return useSyncExternalStore(subscribe, current);
}
