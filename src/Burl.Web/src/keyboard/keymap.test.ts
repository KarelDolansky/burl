import { describe, expect, it } from 'vitest';
import { commands, type CommandDefinition } from './commands';
import { Keymap, noOverrides } from './keymap';

const definitions: CommandDefinition[] = [
  {
    id: 'tab.next',
    title: 'Next tab',
    category: 'Tabs',
    keys: ['Ctrl+Tab', 'Ctrl+PageDown'],
    scope: 'global',
  },
  { id: 'tab.close', title: 'Close tab', category: 'Tabs', keys: ['Ctrl+W'], scope: 'global' },
  { id: 'app.settings', title: 'Settings', category: 'Application', keys: [], scope: 'global' },
];

describe('Keymap', () => {
  it('uses the defaults of commands without overrides', () => {
    const keymap = new Keymap(definitions, noOverrides);

    expect(keymap.keys('tab.next')).toEqual(['Ctrl+Tab', 'Ctrl+PageDown']);
    expect(keymap.commandsOf('Ctrl+W')).toEqual(['tab.close']);
    expect(keymap.label('tab.next')).toBe('Ctrl+Tab');
    expect(keymap.describe('Next tab', 'tab.next')).toBe('Next tab (Ctrl+Tab)');
    expect(keymap.describe('Settings', 'app.settings')).toBe('Settings');
    expect(keymap.isChanged('tab.next')).toBe(false);
  });

  it('replaces the combinations of overridden commands, also with none', () => {
    const keymap = new Keymap(definitions, { 'tab.next': ['Alt+Right'], 'tab.close': [] });

    expect(keymap.keys('tab.next')).toEqual(['Alt+Right']);
    expect(keymap.commandsOf('Ctrl+Tab')).toEqual([]);
    expect(keymap.keys('tab.close')).toEqual([]);
    expect(keymap.isChanged('tab.next')).toBe(true);
    expect(keymap.isChanged('tab.close')).toBe(true);
  });

  it('reports commands that share a combination', () => {
    const keymap = new Keymap(definitions, { 'app.settings': ['Ctrl+W'] });

    expect(keymap.commandsOf('Ctrl+W')).toEqual(['tab.close', 'app.settings']);
    expect(keymap.conflicts('tab.close')).toEqual(['app.settings']);
    expect(keymap.conflicts('tab.next')).toEqual([]);
  });

  it('stores only the commands that differ from their defaults', () => {
    const keymap = new Keymap(definitions, { 'tab.close': ['Ctrl+F4'], 'unknown.command': ['F1'] });

    expect(keymap.withKeys('tab.next', ['Ctrl+Tab'])).toEqual({
      'tab.close': ['Ctrl+F4'],
      'unknown.command': ['F1'],
      'tab.next': ['Ctrl+Tab'],
    });
    expect(keymap.withKeys('tab.close', ['Ctrl+W'])).toEqual({ 'unknown.command': ['F1'] });
    expect(keymap.withDefaults('tab.close')).toEqual({ 'unknown.command': ['F1'] });
  });

  it('has no conflicts and valid ids among the default commands', () => {
    const keymap = new Keymap(commands, noOverrides);

    expect(new Set(commands.map((command) => command.id)).size).toBe(commands.length);
    expect(commands.filter((command) => keymap.conflicts(command.id).length > 0)).toEqual([]);
    for (const command of commands) {
      expect(command.id).toMatch(/^[a-z][a-zA-Z0-9]{0,31}(\.[a-z][a-zA-Z0-9]{0,31}){1,3}$/);
      for (const chord of command.keys) {
        expect(chord).toMatch(
          /^(Ctrl\+)?(Alt\+)?(Shift\+)?(Meta\+)?([A-Z0-9]|F([1-9]|1[0-9]|2[0-4])|Tab|Enter|Escape|Space|Backspace|Delete|Insert|Home|End|PageUp|PageDown|Up|Down|Left|Right|[,./;'`[\]\\=-])$/,
        );
      }
    }
  });
});
