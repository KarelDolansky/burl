import { useEffect } from 'react';
import { applyAppearance, type AppearancePreferences } from './theme';

/** Keeps `<html>` in the look the user chose, once the preferences are loaded. */
export function useApplyAppearance(preferences: AppearancePreferences | undefined): void {
  useEffect(() => {
    if (preferences === undefined) {
      return;
    }
    const media = window.matchMedia('(prefers-contrast: more)');
    const apply = () => {
      applyAppearance(preferences, media.matches);
    };
    apply();
    media.addEventListener('change', apply);
    return () => {
      media.removeEventListener('change', apply);
    };
  }, [preferences]);
}
