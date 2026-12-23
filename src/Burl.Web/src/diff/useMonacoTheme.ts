import { useEffect } from 'react';
import { useAppearance } from '../app/useAppearance';
import { createMonacoTheme } from '../theme/monacoTheme';
import { monaco } from './monaco';

/** Keeps the editors (Monaco has one theme for all of them) in the colours of the UI. */
export function useMonacoTheme(): void {
  const { theme, accent } = useAppearance();
  useEffect(() => {
    const name = `burl-${theme}-${accent}`;
    monaco.editor.defineTheme(name, createMonacoTheme(theme, accent));
    monaco.editor.setTheme(name);
  }, [theme, accent]);
}
