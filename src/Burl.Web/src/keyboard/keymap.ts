import type { Chord } from './chords';
import type { CommandDefinition, CommandId } from './commands';

/** The user's changes: command id → its combinations (empty: no shortcut). Commands not listed keep their defaults. */
export type ShortcutOverrides = Readonly<Record<CommandId, readonly Chord[]>>;

export const noOverrides: ShortcutOverrides = {};

function sameKeys(a: readonly Chord[], b: readonly Chord[]): boolean {
  return a.length === b.length && a.every((chord, index) => chord === b[index]);
}

/** The combinations of every command after the user's changes, and the commands of every combination. */
export class Keymap {
  private readonly byCommand = new Map<CommandId, readonly Chord[]>();
  private readonly byChord = new Map<Chord, CommandId[]>();
  private readonly definitions = new Map<CommandId, CommandDefinition>();

  constructor(
    readonly commands: readonly CommandDefinition[],
    readonly overrides: ShortcutOverrides,
  ) {
    for (const command of commands) {
      const keys = Object.hasOwn(overrides, command.id) ? (overrides[command.id] ?? []) : command.keys;
      this.definitions.set(command.id, command);
      this.byCommand.set(command.id, keys);
      for (const chord of keys) {
        this.byChord.set(chord, [...(this.byChord.get(chord) ?? []), command.id]);
      }
    }
  }

  definition(id: CommandId): CommandDefinition | undefined {
    return this.definitions.get(id);
  }

  keys(id: CommandId): readonly Chord[] {
    return this.byCommand.get(id) ?? [];
  }

  /** The first combination of the command, for tooltips; empty without one. */
  label(id: CommandId): string {
    return this.keys(id)[0] ?? '';
  }

  /** `title (combination)`, or the title alone when the command has no shortcut. */
  describe(title: string, id: CommandId): string {
    const label = this.label(id);
    return label === '' ? title : `${title} (${label})`;
  }

  /** Whether `chord` is one of the command's combinations. */
  isPressed(id: CommandId, chord: Chord | null): boolean {
    return chord !== null && this.keys(id).includes(chord);
  }

  /** Commands bound to the combination, in the order of the registry. */
  commandsOf(chord: Chord): readonly CommandId[] {
    return this.byChord.get(chord) ?? [];
  }

  /** Other commands that share one of the command's combinations. */
  conflicts(id: CommandId): readonly CommandId[] {
    return [
      ...new Set(this.keys(id).flatMap((chord) => this.commandsOf(chord).filter((other) => other !== id))),
    ];
  }

  isChanged(id: CommandId): boolean {
    const definition = this.definitions.get(id);
    return definition !== undefined && !sameKeys(this.keys(id), definition.keys);
  }

  /** The overrides with the command's combinations replaced; a command back at its defaults is left out. */
  withKeys(id: CommandId, keys: readonly Chord[]): ShortcutOverrides {
    const definition = this.definitions.get(id);
    return definition !== undefined && sameKeys(keys, definition.keys)
      ? this.withDefaults(id)
      : { ...this.overrides, [id]: keys };
  }

  /** The overrides with the command at its defaults. */
  withDefaults(id: CommandId): ShortcutOverrides {
    return Object.fromEntries(Object.entries(this.overrides).filter(([command]) => command !== id));
  }
}
