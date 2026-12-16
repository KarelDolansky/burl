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
});

describe('Monaco theme', () => {
  it('takes its colours from the tokens', () => {
    const dark = createMonacoTheme('dark');
    const light = createMonacoTheme('light');

    expect(dark.base).toBe('vs-dark');
    expect(dark.colors['editor.background']).toBe(colorTokens.dark['bg']);
    expect(light.colors['diffEditor.insertedLineBackground']).toBe(colorTokens.light['add-bg']);
    expect(dark.rules.find((r) => r.token === 'keyword')?.foreground).toBe(
      colorTokens.dark['syn-keyword']?.slice(1),
    );
  });

  it('names a missing token', () => {
    expect(() => createMonacoTheme('dark', {})).toThrow(/Design token --[a-z-]+ is missing/);
  });
});
