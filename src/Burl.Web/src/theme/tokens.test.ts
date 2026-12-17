import { describe, expect, it } from 'vitest';
import { createMonacoTheme } from './monacoTheme';
import { colorTokens, parseColorTokens } from './tokens';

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

  it('names a missing token', () => {
    expect(() => createMonacoTheme('dark', {})).toThrow(/Design token --[a-z-]+ is missing/);
  });
});
