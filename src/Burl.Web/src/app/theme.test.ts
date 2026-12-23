import { describe, expect, it } from 'vitest';
import tokensCss from '../theme/tokens.css?raw';
import { applyAppearance, nextTheme, type AppearancePreferences } from './theme';

const defaults: AppearancePreferences = {
  theme: 'System',
  darkTheme: 'Graphite',
  contrast: 'System',
  accentColor: 'Blue',
  density: 'Compact',
  uiFontSize: 12.5,
};

function applied(change: Partial<AppearancePreferences>, systemWantsContrast = false): HTMLElement {
  const root = document.createElement('html');
  applyAppearance({ ...defaults, theme: 'Dark', darkTheme: 'Slate', accentColor: 'Pink' }, true, root);
  applyAppearance({ ...defaults, ...change }, systemWantsContrast, root);
  return root;
}

describe('applyAppearance', () => {
  it('sets no attributes for the defaults', () => {
    expect(applied({}).getAttributeNames()).toEqual(['style']);
  });

  it('marks the scheme, the dark theme and the accent', () => {
    const { dataset } = applied({ theme: 'Light', darkTheme: 'Slate', accentColor: 'Teal' });
    expect(dataset['theme']).toBe('light');
    expect(dataset['darkTheme']).toBe('slate');
    expect(dataset['accent']).toBe('teal');
  });

  it('uses high contrast when the user or, by default, the system asks for it', () => {
    expect(applied({ contrast: 'High' }).dataset['contrast']).toBe('high');
    expect(applied({}, true).dataset['contrast']).toBe('high');
    expect(applied({ contrast: 'Standard' }, true).dataset['contrast']).toBeUndefined();
  });

  it('sets the sizes of tokens.css by default', () => {
    const { style } = applied({});
    for (const name of ['--fs-ui', '--fs-small', '--row-h', '--pane-head-h', '--pad']) {
      expect(tokensCss).toContain(`${name}: ${style.getPropertyValue(name)};`);
    }
  });

  it('grows the rows with the density and the font', () => {
    expect(applied({ density: 'Comfortable' }).style.getPropertyValue('--row-h')).toBe('28px');
    expect(applied({ uiFontSize: 16 }).style.getPropertyValue('--row-h')).toBe('28px');
  });

  it('cycles system, light, dark', () => {
    expect([nextTheme('System'), nextTheme('Light'), nextTheme('Dark')]).toEqual(['Light', 'Dark', 'System']);
  });
});
