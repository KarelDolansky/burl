import type { Chord } from '../keyboard/chords';
import type { CommandId } from '../keyboard/commands';
import { Keymap, type ShortcutOverrides } from '../keyboard/keymap';

/** Most combinations one command keeps (the settings file allows no more). */
export const maxCombinations = 4;

/** The overrides with `chord` added to the command and taken from every other command that had it. */
export function assignChord(keymap: Keymap, id: CommandId, chord: Chord): ShortcutOverrides {
  let current = keymap;
  for (const other of keymap.commandsOf(chord).filter((candidate) => candidate !== id)) {
    current = new Keymap(
      current.commands,
      current.withKeys(
        other,
        current.keys(other).filter((key) => key !== chord),
      ),
    );
  }
  const keys = current.keys(id);
  return keys.includes(chord) ? current.overrides : current.withKeys(id, [...keys, chord]);
}

/** The overrides without `chord` on the command. */
export function removeChord(keymap: Keymap, id: CommandId, chord: Chord): ShortcutOverrides {
  return keymap.withKeys(
    id,
    keymap.keys(id).filter((key) => key !== chord),
  );
}

/** What the search finds a command by: its title, category, id and combinations. */
export function searchTexts(keymap: Keymap, id: CommandId): string[] {
  const definition = keymap.definition(id);
  return [definition?.title ?? '', definition?.category ?? '', id, ...keymap.keys(id)];
}
