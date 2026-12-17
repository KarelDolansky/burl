import { colorTokens, type ColorScheme, type ColorTokens } from './tokens';

/** The shape of Monaco's IStandaloneThemeData, so the theme is plain data until Monaco is loaded. */
export interface MonacoThemeData {
  base: 'vs' | 'vs-dark';
  inherit: boolean;
  rules: { token: string; foreground?: string; fontStyle?: string }[];
  colors: Record<string, string>;
}

export const monacoThemeName: Record<ColorScheme, string> = { light: 'burl-light', dark: 'burl-dark' };

function token(tokens: ColorTokens, name: string): string {
  const value = tokens[name];
  if (value === undefined) {
    throw new Error(`Design token --${name} is missing from tokens.css.`);
  }

  return value;
}

/** Editor theme built from the design tokens of one colour scheme. */
export function createMonacoTheme(
  scheme: ColorScheme,
  tokens: ColorTokens = colorTokens[scheme],
): MonacoThemeData {
  const color = (name: string) => token(tokens, name);
  const rule = (name: string) => color(name).slice(1);
  return {
    base: scheme === 'dark' ? 'vs-dark' : 'vs',
    inherit: true,
    rules: [
      { token: 'keyword', foreground: rule('syn-keyword') },
      { token: 'string', foreground: rule('syn-string') },
      { token: 'comment', foreground: rule('syn-comment'), fontStyle: 'italic' },
      { token: 'number', foreground: rule('syn-number') },
      { token: 'type', foreground: rule('syn-type') },
      { token: 'function', foreground: rule('syn-function') },
      { token: 'tag', foreground: rule('syn-tag') },
    ],
    colors: {
      'editor.background': color('bg'),
      'editor.foreground': color('text'),
      'editorLineNumber.foreground': color('muted'),
      'editorLineNumber.activeForeground': color('text'),
      'editor.selectionBackground': color('text-select'),
      'editor.lineHighlightBackground': color('hover'),
      'editorGutter.background': color('bg'),
      'editorWidget.background': color('panel'),
      'editorWidget.border': color('border'),
      focusBorder: color('focus'),
      'diffEditor.insertedLineBackground': color('add-bg'),
      'diffEditor.insertedTextBackground': color('add-strong'),
      'diffEditor.removedLineBackground': color('del-bg'),
      'diffEditor.removedTextBackground': color('del-strong'),
      'editorOverviewRuler.addedForeground': color('add-strong'),
      'editorOverviewRuler.deletedForeground': color('del-strong'),
      'editorOverviewRuler.modifiedForeground': color('mod-strong'),
      'editorOverviewRuler.border': color('border'),
    },
  };
}
