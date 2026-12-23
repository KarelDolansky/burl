import accentsCss from './accents.css?raw';
import contrastCss from './contrast.css?raw';
import slateCss from './slate.css?raw';
import tokensCss from './tokens.css?raw';

export type ColorScheme = 'light' | 'dark';

/** The colours in effect: the light scheme, the dark scheme in one of its themes, or either in high contrast. */
export type ThemeName = 'light' | 'dark' | 'slate' | 'light-contrast' | 'dark-contrast';

export const accents = ['blue', 'teal', 'green', 'violet', 'orange', 'pink'] as const;
export type Accent = (typeof accents)[number];

export function isAccent(value: string | undefined): value is Accent {
  return accents.some((accent) => accent === value);
}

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

/** Overrides of the high-contrast themes (contrast.css). */
export const contrastTokens = parseColorTokens(contrastCss);

/** Every colour of each theme with the blue accent. */
export const themeTokens: Record<ThemeName, ColorTokens> = {
  light: colorTokens.light,
  dark: colorTokens.dark,
  slate: { ...colorTokens.dark, ...slateTokens.dark },
  'light-contrast': { ...colorTokens.light, ...contrastTokens.light },
  'dark-contrast': { ...colorTokens.dark, ...contrastTokens.dark },
};

/** Overrides of each accent (accents.css); blue is the one of tokens.css. */
export const accentTokens: Record<Accent, Record<ColorScheme, ColorTokens>> = {
  blue: { light: {}, dark: {} },
  teal: accentBlock('teal'),
  green: accentBlock('green'),
  violet: accentBlock('violet'),
  orange: accentBlock('orange'),
  pink: accentBlock('pink'),
};

function accentBlock(accent: Accent): Record<ColorScheme, ColorTokens> {
  const start = accentsCss.indexOf(`[data-accent='${accent}']`);
  return parseColorTokens(accentsCss.slice(start, accentsCss.indexOf('}', start)));
}

export function isHighContrast(theme: ThemeName): boolean {
  return theme === 'light-contrast' || theme === 'dark-contrast';
}

export function schemeOf(theme: ThemeName): ColorScheme {
  return theme === 'light' || theme === 'light-contrast' ? 'light' : 'dark';
}

/** Every colour of a theme with an accent; the high-contrast themes keep their own. */
export function tokensOf(theme: ThemeName, accent: Accent): ColorTokens {
  return isHighContrast(theme)
    ? themeTokens[theme]
    : { ...themeTokens[theme], ...accentTokens[accent][schemeOf(theme)] };
}
