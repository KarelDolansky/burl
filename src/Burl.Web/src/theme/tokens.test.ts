import { describe, expect, it } from 'vitest';
import { createMonacoTheme } from './monacoTheme';
import {
  accents,
  accentTokens,
  colorTokens,
  contrastTokens,
  parseColorTokens,
  schemeOf,
  slateTokens,
  themeTokens,
  tokensOf,
  type ThemeName,
} from './tokens';

type Rgb = [number, number, number];

function rgba(hex: string): { rgb: Rgb; alpha: number } {
  const channel = (start: number) => Number.parseInt(hex.slice(start, start + 2), 16);
  return { rgb: [channel(1), channel(3), channel(5)], alpha: hex.length === 9 ? channel(7) / 255 : 1 };
}

/** `top` painted over the opaque `base`. */
function over(top: string, base: Rgb): Rgb {
  const { rgb, alpha } = rgba(top);
  const mix = (a: number, b: number) => a * alpha + b * (1 - alpha);
  return [mix(rgb[0], base[0]), mix(rgb[1], base[1]), mix(rgb[2], base[2])];
}

/** WCAG 2 contrast ratio of two opaque colours. */
function contrast(a: Rgb, b: Rgb): number {
  const luminance = (rgb: Rgb) => {
    const [r, g, bl] = rgb.map((value) => {
      const c = value / 255;
      return c <= 0.04045 ? c / 12.92 : ((c + 0.055) / 1.055) ** 2.4;
    }) as Rgb;
    return 0.2126 * r + 0.7152 * g + 0.0722 * bl;
  };
  const [light, dark] = [luminance(a), luminance(b)].sort((x, y) => y - x) as [number, number];
  return (light + 0.05) / (dark + 0.05);
}

const themes: readonly ThemeName[] = ['light', 'dark', 'slate', 'light-contrast', 'dark-contrast'];

const syntaxTokens = ['keyword', 'string', 'comment', 'number', 'type', 'function', 'tag'].map(
  (name) => `syn-${name}`,
);

describe('design tokens', () => {
  it('defines every colour for both schemes', () => {
    expect(Object.keys(colorTokens.light).length).toBeGreaterThan(30);
    expect(Object.keys(colorTokens.dark)).toEqual(Object.keys(colorTokens.light));
  });

  it('has eight graph lanes', () => {
    for (let lane = 0; lane < 8; lane++) {
      expect(colorTokens.dark[`lane-${String(lane)}`]).toMatch(/^#[0-9a-f]{6}$/);
    }
  });

  it('keeps the check states readable on the background, the panels and a selected row', () => {
    for (const theme of themes) {
      const tokens = themeTokens[theme];
      for (const state of ['status-ok', 'status-fail', 'status-pending']) {
        for (const surface of ['bg', 'panel', 'select']) {
          const ratio = contrast(rgba(tokens[state] ?? '').rgb, rgba(tokens[surface] ?? '').rgb);
          expect(ratio, `${theme} ${state} on ${surface}`).toBeGreaterThanOrEqual(4.5);
        }
      }
    }
  });

  it('keeps text and muted text readable on the background and the panels', () => {
    for (const theme of themes) {
      const tokens = themeTokens[theme];
      for (const foreground of ['text', 'muted']) {
        for (const surface of ['bg', 'panel', 'panel-2']) {
          const ratio = contrast(rgba(tokens[foreground] ?? '').rgb, rgba(tokens[surface] ?? '').rgb);
          expect(ratio, `${theme} ${foreground} on ${surface}`).toBeGreaterThanOrEqual(4.5);
        }
      }
    }
  });

  it('keeps secondary text readable on a selected row and the title bar', () => {
    for (const theme of themes) {
      for (const accent of accents) {
        const color = (name: string) => rgba(tokensOf(theme, accent)[name] ?? '').rgb;
        const where = `${accent} in ${theme}`;
        expect(contrast(color('muted-select'), color('select')), where).toBeGreaterThanOrEqual(4.5);
        expect(contrast(color('muted'), color('titlebar')), where).toBeGreaterThanOrEqual(4.5);
      }
    }
  });

  it('keeps text readable on the tints of notices and changed lines', () => {
    for (const theme of themes) {
      const tokens = themeTokens[theme];
      for (const kind of ['add', 'del', 'mod']) {
        for (const surface of ['bg', 'panel', 'panel-2']) {
          const tint = over(tokens[`${kind}-bg`] ?? '', rgba(tokens[surface] ?? '').rgb);
          for (const foreground of ['text', 'muted-select']) {
            const ratio = contrast(rgba(tokens[foreground] ?? '').rgb, tint);
            expect(ratio, `${theme} ${foreground} on ${kind}-bg over ${surface}`).toBeGreaterThanOrEqual(4.5);
          }
        }
      }
    }
  });

  it('keeps the marks of changed lines visible on the editor surfaces', () => {
    for (const theme of themes) {
      const tokens = themeTokens[theme];
      for (const kind of ['add', 'del', 'mod']) {
        for (const surface of ['bg', 'panel']) {
          const ratio = contrast(rgba(tokens[`${kind}-mark`] ?? '').rgb, rgba(tokens[surface] ?? '').rgb);
          expect(ratio, `${theme} ${kind}-mark on ${surface}`).toBeGreaterThanOrEqual(3);
        }
      }
    }
  });

  it('changes only dark colours of existing tokens in the Slate theme', () => {
    expect(Object.keys(slateTokens.dark).length).toBeGreaterThan(0);
    for (const [name, value] of Object.entries(slateTokens.light)) {
      expect(colorTokens.light[name], `--${name}`).toBe(value);
    }
    expect(Object.keys(themeTokens.slate)).toEqual(Object.keys(colorTokens.dark));
  });

  it('keeps text at 7:1 and dividers at 3:1 in the high-contrast themes', () => {
    expect(Object.keys(contrastTokens.light).filter((name) => !(name in colorTokens.light))).toEqual([]);
    for (const theme of ['light-contrast', 'dark-contrast'] as const) {
      const color = (name: string) => rgba(themeTokens[theme][name] ?? '').rgb;
      for (const surface of ['bg', 'panel', 'panel-2', 'titlebar', 'hover']) {
        for (const name of ['text', 'muted']) {
          const ratio = contrast(color(name), color(surface));
          expect(ratio, `${theme} ${name} on ${surface}`).toBeGreaterThanOrEqual(7);
        }
        const divider = contrast(color('border'), color(surface));
        expect(divider, `${theme} border on ${surface}`).toBeGreaterThanOrEqual(3);
      }
      expect(contrast(color('text'), color('select')), `${theme} select`).toBeGreaterThanOrEqual(7);
      expect(contrast(color('accent-text'), color('accent')), `${theme} accent`).toBeGreaterThanOrEqual(7);
      for (const name of syntaxTokens) {
        expect(contrast(color(name), color('bg')), `${theme} ${name}`).toBeGreaterThanOrEqual(7);
      }
    }
  });

  it('keeps every accent readable as text, under its own text and as the selection', () => {
    for (const accent of accents.filter((name) => name !== 'blue')) {
      expect(Object.keys(accentTokens[accent].light)).toEqual([
        'accent',
        'accent-text',
        'select',
        'focus',
        'age-new',
      ]);
      for (const theme of ['light', 'dark', 'slate'] as const) {
        const tokens = tokensOf(theme, accent);
        const color = (name: string) => rgba(tokens[name] ?? '').rgb;
        const where = `${accent} in ${theme}`;
        for (const surface of ['bg', 'panel']) {
          expect(contrast(color('accent'), color(surface)), where).toBeGreaterThanOrEqual(4.5);
          expect(contrast(color('focus'), color(surface)), where).toBeGreaterThanOrEqual(3);
        }
        expect(contrast(color('accent-text'), color('accent')), where).toBeGreaterThanOrEqual(4.5);
        expect(contrast(color('text'), color('select')), where).toBeGreaterThanOrEqual(7);
        for (const state of ['status-ok', 'status-fail', 'status-pending']) {
          expect(contrast(color(state), color('select')), `${where} ${state}`).toBeGreaterThanOrEqual(4.5);
        }
      }
    }
  });

  it('reads light-dark pairs', () => {
    const parsed = parseColorTokens(':root { --bg: light-dark(#FFFFFF, #101010); --pad: 6px; }');

    expect(parsed).toEqual({ light: { bg: '#ffffff' }, dark: { bg: '#101010' } });
  });

  it('reads colours with an alpha channel', () => {
    const parsed = parseColorTokens(':root { --add-bg: light-dark(#3A944340, #5cb46a4d); }');

    expect(parsed).toEqual({ light: { 'add-bg': '#3a944340' }, dark: { 'add-bg': '#5cb46a4d' } });
  });

  it('keeps the diff colours translucent so a text selection under them stays visible', () => {
    for (const scheme of ['light', 'dark'] as const) {
      for (const name of ['add-bg', 'add-strong', 'del-bg', 'del-strong', 'mod-bg', 'mod-strong']) {
        const alpha = Number.parseInt(colorTokens[scheme][name]?.slice(7) ?? 'ff', 16);
        expect(alpha, `${scheme} --${name}`).toBeLessThan(0xff);
      }
    }
  });
});

describe('code on diff colours', () => {
  const surfaces = ['bg', 'panel'];
  const kinds = ['add', 'del', 'mod'];

  function token(theme: ThemeName, name: string): string {
    const value = themeTokens[theme][name];
    if (value === undefined) {
      throw new Error(`--${name} is missing`);
    }
    return value;
  }

  it('keeps every syntax colour at 4.5:1 on the editor surfaces', () => {
    for (const scheme of themes) {
      for (const surface of surfaces) {
        for (const name of syntaxTokens) {
          const ratio = contrast(rgba(token(scheme, name)).rgb, rgba(token(scheme, surface)).rgb);
          expect(ratio, `${scheme} --${name} on --${surface}`).toBeGreaterThanOrEqual(4.5);
        }
      }
    }
  });

  it('keeps code readable on a changed line and under the intra-line highlight on top of it', () => {
    for (const scheme of themes) {
      for (const surface of surfaces) {
        for (const kind of kinds) {
          const line = over(token(scheme, `${kind}-bg`), rgba(token(scheme, surface)).rgb);
          const highlight = over(token(scheme, `${kind}-strong`), line);
          const text = rgba(token(scheme, 'text')).rgb;
          const where = `${scheme} --${kind} on --${surface}`;
          expect(contrast(text, line), `text, ${where}`).toBeGreaterThanOrEqual(7);
          expect(contrast(text, highlight), `text, ${where}-strong`).toBeGreaterThanOrEqual(7);
          for (const name of syntaxTokens) {
            const color = rgba(token(scheme, name)).rgb;
            expect(contrast(color, line), `--${name}, ${where}`).toBeGreaterThanOrEqual(4.5);
            expect(contrast(color, highlight), `--${name}, ${where}-strong`).toBeGreaterThanOrEqual(3.5);
          }
        }
      }
    }
  });
});

describe('Monaco theme', () => {
  it('takes its colours from the tokens', () => {
    const dark = createMonacoTheme('dark');
    const light = createMonacoTheme('light');

    expect(dark.base).toBe('vs-dark');
    expect(dark.colors['editor.background']).toBe(colorTokens.dark['bg']);
    expect(light.colors['diffEditor.insertedLineBackground']).toBe(colorTokens.light['add-bg']);
    expect(light.colors['editor.selectionBackground']).toBe(colorTokens.light['text-select']);
    expect(dark.rules.find((r) => r.token === 'keyword')?.foreground).toBe(
      colorTokens.dark['syn-keyword']?.slice(1),
    );
  });

  it('gives the Slate theme its own panel colours on the dark base', () => {
    const slate = createMonacoTheme('slate');

    expect(slate.base).toBe('vs-dark');
    expect(slate.colors['editorWidget.background']).toBe(slateTokens.dark['panel']);
    expect(slate.colors['editor.background']).toBe(colorTokens.dark['bg']);
  });

  it('takes the accent, but not in high contrast', () => {
    const focus = (theme: ThemeName, accent: 'blue' | 'teal') =>
      createMonacoTheme(theme, accent).colors['focusBorder'];

    expect(focus('dark', 'teal')).toBe(accentTokens.teal.dark['focus']);
    expect(focus('dark-contrast', 'teal')).toBe(focus('dark-contrast', 'blue'));
    expect(schemeOf('light-contrast')).toBe('light');
  });

  it('names a missing token', () => {
    expect(() => createMonacoTheme('dark', 'blue', {})).toThrow(/Design token --[a-z-]+ is missing/);
  });
});
