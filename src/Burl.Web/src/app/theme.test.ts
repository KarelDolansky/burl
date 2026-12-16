import { describe, expect, it } from 'vitest';
import { applyTheme, nextTheme } from './theme';

describe('applyTheme', () => {
  it('forces a scheme with data-theme and removes it to follow the system', () => {
    const root = document.createElement('html');

    applyTheme('Dark', root);
    expect(root.dataset['theme']).toBe('dark');
    applyTheme('Light', root);
    expect(root.dataset['theme']).toBe('light');
    applyTheme('System', root);
    expect(root.dataset['theme']).toBeUndefined();
  });

  it('cycles system, light, dark', () => {
    expect([nextTheme('System'), nextTheme('Light'), nextTheme('Dark')]).toEqual(['Light', 'Dark', 'System']);
  });
});
