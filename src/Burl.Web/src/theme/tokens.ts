import slateCss from './slate.css?raw';
import tokensCss from './tokens.css?raw';

export type ColorScheme = 'light' | 'dark';

/** The colours in effect: the light scheme, or the dark scheme in one of its themes. */
export type ThemeName = 'light' | 'dark' | 'slate';

/** Colour tokens by name without the leading dashes, for code that cannot use CSS variables (Monaco, canvas). */
export type ColorTokens = Readonly<Record<string, string>>;

const pair =
  /--([a-z0-9-]+):\s*light-dark\(\s*(#[0-9a-f]{6}(?:[0-9a-f]{2})?)\s*,\s*(#[0-9a-f]{6}(?:[0-9a-f]{2})?)\s*\)/gi;

/** Reads the light-dark() colour pairs of a token stylesheet; tokens.css stays the single source of colours. */
export function parseColorTokens(css: string): Record<ColorScheme, ColorTokens> {
  const light: Record<string, string> = {};
  const dark: Record<string, string> = {};
  for (const [, name, lightValue, darkValue] of css.matchAll(pair)) {
    if (name === undefined || lightValue === undefined || darkValue === undefined) {
      continue;
    }

    light[name] = lightValue.toLowerCase();
    dark[name] = darkValue.toLowerCase();
  }

  return { light, dark };
}

export const colorTokens = parseColorTokens(tokensCss);

/** Overrides of the Slate dark theme (slate.css); its light values repeat tokens.css. */
export const slateTokens = parseColorTokens(slateCss);

/** Every colour of each theme. */
export const themeTokens: Record<ThemeName, ColorTokens> = {
  light: colorTokens.light,
  dark: colorTokens.dark,
  slate: { ...colorTokens.dark, ...slateTokens.dark },
};
