import { describe, expect, it } from 'vitest';
import type { CommandDefinition } from '../keyboard/commands';
import { Keymap, noOverrides } from '../keyboard/keymap';
import { assignChord, matchesSearch, removeChord } from './shortcutEdits';

const definitions: CommandDefinition[] = [
  {
    id: 'tab.next',
    title: 'Next tab',
    category: 'Tabs',
    keys: ['Ctrl+Tab', 'Ctrl+PageDown'],
    scope: 'global',
  },
  { id: 'tab.close', title: 'Close tab', category: 'Tabs', keys: ['Ctrl+W'], scope: 'global' },
  { id: 'app.settings', title: 'Settings', category: 'Application', keys: ['Ctrl+,'], scope: 'global' },
];

describe('shortcut edits', () => {
  const keymap = new Keymap(definitions, noOverrides);

  it('adds a combination after the existing ones', () => {
    expect(assignChord(keymap, 'tab.close', 'Ctrl+F4')).toEqual({ 'tab.close': ['Ctrl+W', 'Ctrl+F4'] });
  });

  it('moves a combination from the commands that had it', () => {
    expect(assignChord(keymap, 'app.settings', 'Ctrl+W')).toEqual({
      'tab.close': [],
      'app.settings': ['Ctrl+,', 'Ctrl+W'],
    });
  });

  it('removes a combination and drops an override that returns to the default', () => {
    const changed = new Keymap(definitions, { 'tab.next': ['Ctrl+Tab', 'Ctrl+PageDown', 'Alt+Right'] });

    expect(removeChord(keymap, 'tab.next', 'Ctrl+PageDown')).toEqual({ 'tab.next': ['Ctrl+Tab'] });
    expect(removeChord(changed, 'tab.next', 'Alt+Right')).toEqual({});
  });

  it('searches titles, categories, ids and combinations', () => {
    expect(matchesSearch(keymap, 'tab.close', 'close')).toBe(true);
    expect(matchesSearch(keymap, 'tab.close', 'TABS')).toBe(true);
    expect(matchesSearch(keymap, 'tab.close', 'ctrl+w')).toBe(true);
    expect(matchesSearch(keymap, 'tab.close', 'settings')).toBe(false);
    expect(matchesSearch(keymap, 'app.settings', '  ')).toBe(true);
  });
});
