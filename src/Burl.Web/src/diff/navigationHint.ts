import type { Keymap } from '../keyboard/keymap';
import type { Direction } from './navigation';

/** What F7 and Shift+F7 say at the last and the first `target` of a file, before they go to another file. */
export function navigationHint(target: 'change' | 'conflict', direction: Direction, keymap: Keymap): string {
  const [edge, command, file] =
    direction === 1
      ? (['Last', 'diff.nextChange', 'next'] as const)
      : (['First', 'diff.previousChange', 'previous'] as const);
  const key = keymap.label(command);
  return `${edge} ${target}. ${key === '' ? 'Go on' : `Press ${key} again`} for the ${file} file.`;
}
