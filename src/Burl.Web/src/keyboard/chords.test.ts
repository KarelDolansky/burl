import { describe, expect, it } from 'vitest';
import { belongsToTextField, chordOf } from './chords';

interface Press {
  key: string;
  code?: string;
  ctrl?: boolean;
  alt?: boolean;
  shift?: boolean;
  meta?: boolean;
  altGraph?: boolean;
}

function chord(press: Press): string | null {
  return chordOf({
    key: press.key,
    code: press.code ?? '',
    ctrlKey: press.ctrl ?? false,
    altKey: press.alt ?? false,
    shiftKey: press.shift ?? false,
    metaKey: press.meta ?? false,
    getModifierState: (modifier: string) => modifier === 'AltGraph' && press.altGraph === true,
  });
}

describe('chordOf', () => {
  it('names modifiers in a fixed order before the key', () => {
    expect(chord({ key: 'Tab', code: 'Tab', ctrl: true, shift: true })).toBe('Ctrl+Shift+Tab');
    expect(chord({ key: 'T', code: 'KeyT', ctrl: true, shift: true })).toBe('Ctrl+Shift+T');
    expect(chord({ key: 'F7', code: 'F7', shift: true })).toBe('Shift+F7');
    expect(chord({ key: 'a', code: 'KeyA', ctrl: true, alt: true, shift: true, meta: true })).toBe(
      'Ctrl+Alt+Shift+Meta+A',
    );
  });

  it('follows the layout for letters and the position for digits and punctuation', () => {
    expect(chord({ key: 'z', code: 'KeyY', ctrl: true })).toBe('Ctrl+Z');
    expect(chord({ key: 'ф', code: 'KeyA', ctrl: true })).toBe('Ctrl+A');
    expect(chord({ key: '+', code: 'Digit1', ctrl: true })).toBe('Ctrl+1');
    expect(chord({ key: 'ě', code: 'Digit2', alt: true })).toBe('Alt+2');
    expect(chord({ key: ',', code: 'Comma', ctrl: true })).toBe('Ctrl+,');
    expect(chord({ key: 'PageDown', code: 'PageDown', ctrl: true })).toBe('Ctrl+PageDown');
    expect(chord({ key: 'ArrowLeft', code: 'ArrowLeft', alt: true })).toBe('Alt+Left');
    expect(chord({ key: '1', code: 'Numpad1', alt: true })).toBe('Alt+1');
  });

  it('falls back to the key when the event has no code', () => {
    expect(chord({ key: 'd', ctrl: true })).toBe('Ctrl+D');
    expect(chord({ key: 'ArrowDown' })).toBe('Down');
    expect(chord({ key: 'F5' })).toBe('F5');
    expect(chord({ key: ',', ctrl: true })).toBe('Ctrl+,');
  });

  it('ignores modifiers alone, unnamed keys and AltGr', () => {
    expect(chord({ key: 'Control', code: 'ControlLeft', ctrl: true })).toBeNull();
    expect(chord({ key: 'Shift', code: 'ShiftLeft', shift: true })).toBeNull();
    expect(chord({ key: 'AudioVolumeUp', code: 'AudioVolumeUp' })).toBeNull();
    expect(chord({ key: '@', code: 'KeyV', ctrl: true, alt: true, altGraph: true })).toBeNull();
  });
});

describe('belongsToTextField', () => {
  it('leaves typing and plain editing keys to text fields', () => {
    expect(belongsToTextField('A')).toBe(true);
    expect(belongsToTextField('Shift+A')).toBe(true);
    expect(belongsToTextField('Tab')).toBe(true);
    expect(belongsToTextField('Left')).toBe(true);
  });

  it('keeps combinations with Ctrl, Alt or Meta, function keys and Escape for commands', () => {
    expect(belongsToTextField('Ctrl+W')).toBe(false);
    expect(belongsToTextField('Alt+Left')).toBe(false);
    expect(belongsToTextField('Meta+K')).toBe(false);
    expect(belongsToTextField('F5')).toBe(false);
    expect(belongsToTextField('Shift+F7')).toBe(false);
    expect(belongsToTextField('Escape')).toBe(false);
  });
});
