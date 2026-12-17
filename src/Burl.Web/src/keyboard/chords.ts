/**
 * Key combinations as text, such as `Ctrl+Shift+Tab`: modifiers in the order Ctrl, Alt, Shift, Meta, then one key.
 * Letters follow the keyboard layout (`Ctrl+Z` is the key labelled Z); digits, punctuation and the other keys are
 * named by their position, so `Ctrl+1` and `Ctrl+,` work the same on every layout.
 */
export type Chord = string;

const modifierKeys = new Set(['Control', 'Alt', 'AltGraph', 'Shift', 'Meta', 'OS', 'Super', 'Hyper', 'Fn']);

const namedKeys: Readonly<Record<string, string>> = {
  Tab: 'Tab',
  Enter: 'Enter',
  NumpadEnter: 'Enter',
  Escape: 'Escape',
  Space: 'Space',
  ' ': 'Space',
  Backspace: 'Backspace',
  Delete: 'Delete',
  Insert: 'Insert',
  Home: 'Home',
  End: 'End',
  PageUp: 'PageUp',
  PageDown: 'PageDown',
  ArrowUp: 'Up',
  ArrowDown: 'Down',
  ArrowLeft: 'Left',
  ArrowRight: 'Right',
  Comma: ',',
  Period: '.',
  Slash: '/',
  Semicolon: ';',
  Quote: "'",
  Backquote: '`',
  BracketLeft: '[',
  BracketRight: ']',
  Backslash: '\\',
  Equal: '=',
  Minus: '-',
};

const punctuation = new Set([',', '.', '/', ';', "'", '`', '[', ']', '\\', '=', '-']);

/** The key of a combination from the physical key, or from the produced character when the event has no code. */
function keyName(event: Pick<KeyboardEvent, 'key' | 'code'>): string | null {
  const { key, code } = event;
  if (/^Key[A-Z]$/.test(code)) {
    return /^[a-zA-Z]$/.test(key) ? key.toUpperCase() : code.slice(3);
  }
  if (/^(Digit|Numpad)[0-9]$/.test(code)) {
    return code.slice(-1);
  }
  if (/^F([1-9]|1[0-9]|2[0-4])$/.test(code)) {
    return code;
  }
  if (code !== '' && code !== 'Unidentified') {
    return namedKeys[code] ?? null;
  }
  if (/^[a-zA-Z0-9]$/.test(key)) {
    return key.toUpperCase();
  }
  if (/^F([1-9]|1[0-9]|2[0-4])$/.test(key) || punctuation.has(key)) {
    return key;
  }
  return namedKeys[key] ?? null;
}

/**
 * The combination a key press stands for; null for a modifier on its own, a key without a name here, and
 * AltGr, which types characters rather than running commands.
 */
export function chordOf(
  event: Pick<
    KeyboardEvent,
    'key' | 'code' | 'ctrlKey' | 'altKey' | 'shiftKey' | 'metaKey' | 'getModifierState'
  >,
): Chord | null {
  if (modifierKeys.has(event.key) || event.getModifierState('AltGraph')) {
    return null;
  }
  const key = keyName(event);
  if (key === null) {
    return null;
  }
  return [
    event.ctrlKey ? 'Ctrl' : null,
    event.altKey ? 'Alt' : null,
    event.shiftKey ? 'Shift' : null,
    event.metaKey ? 'Meta' : null,
    key,
  ]
    .filter((part) => part !== null)
    .join('+');
}

/** Whether a text field handles the combination itself: no Ctrl, Alt or Meta, and not a function key or Escape. */
export function belongsToTextField(chord: Chord): boolean {
  const parts = chord.split('+');
  const key = parts.at(-1) ?? '';
  return (
    !parts.slice(0, -1).some((modifier) => modifier !== 'Shift') &&
    !/^F([1-9]|1[0-9]|2[0-4])$/.test(key) &&
    key !== 'Escape'
  );
}
