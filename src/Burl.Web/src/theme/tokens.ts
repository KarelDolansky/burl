import tokensCss from './tokens.css?raw';

export type ColorScheme = 'light' | 'dark';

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
