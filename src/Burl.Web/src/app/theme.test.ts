import { describe, expect, it } from 'vitest';
import { applyTheme, nextTheme } from './theme';

describe('applyTheme', () => {
  it('forces a scheme with data-theme and removes it to follow the system', () => {
    const root = document.createElement('html');

    applyTheme('Dark', 'Graphite', root);
    expect(root.dataset['theme']).toBe('dark');
    applyTheme('Light', 'Graphite', root);
    expect(root.dataset['theme']).toBe('light');
    applyTheme('System', 'Graphite', root);
    expect(root.dataset['theme']).toBeUndefined();
  });

  it('marks the Slate dark theme with data-dark-theme and removes it for Graphite', () => {
    const root = document.createElement('html');

    applyTheme('System', 'Slate', root);
    expect(root.dataset['darkTheme']).toBe('slate');
    applyTheme('System', 'Graphite', root);
    expect(root.dataset['darkTheme']).toBeUndefined();
  });

  it('cycles system, light, dark', () => {
    expect([nextTheme('System'), nextTheme('Light'), nextTheme('Dark')]).toEqual(['Light', 'Dark', 'System']);
  });
});
