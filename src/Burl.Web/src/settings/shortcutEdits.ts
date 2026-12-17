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

/** Whether the command's title, category, id or one of its combinations contains the search text. */
export function matchesSearch(keymap: Keymap, id: CommandId, search: string): boolean {
  const needle = search.trim().toLowerCase();
  const definition = keymap.definition(id);
  return (
    needle === '' ||
    [definition?.title ?? '', definition?.category ?? '', id, ...keymap.keys(id)].some((text) =>
      text.toLowerCase().includes(needle),
    )
  );
}
