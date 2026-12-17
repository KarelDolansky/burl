import { useState, type KeyboardEvent } from 'react';
import { chordOf, type Chord } from '../keyboard/chords';
import { commands, type CommandDefinition, type CommandId } from '../keyboard/commands';
import { noOverrides } from '../keyboard/keymap';
import { useKeymap } from '../keyboard/useCommand';
import { useShortcutOverrides } from '../keyboard/useShortcutOverrides';
import { ErrorMessage } from '../ui/ErrorMessage';
import { CloseIcon } from '../ui/icons';
import { assignChord, matchesSearch, maxCombinations, removeChord } from './shortcutEdits';

const buttonClass =
  'h-6 rounded-ui border border-border bg-bg px-2 text-small hover:bg-hover disabled:text-muted disabled:hover:bg-bg';

interface Conflict {
  id: CommandId;
  chord: Chord;
  others: readonly CommandId[];
}

function categories(definitions: readonly CommandDefinition[]): [string, CommandDefinition[]][] {
  const grouped = new Map<string, CommandDefinition[]>();
  for (const definition of definitions) {
    grouped.set(definition.category, [...(grouped.get(definition.category) ?? []), definition]);
  }
  return [...grouped];
}

/**
 * Settings → Keyboard shortcuts: every command with its combinations, searchable. A new combination is recorded from
 * the next key press; one that another command has needs confirmation and moves to this command. Only the changes
 * to the defaults are saved.
 */
export function ShortcutSettings() {
  const keymap = useKeymap();
  const { overrides, loaded, save, error } = useShortcutOverrides();
  const [search, setSearch] = useState('');
  const [recording, setRecording] = useState<CommandId | null>(null);
  const [conflict, setConflict] = useState<Conflict | null>(null);
  const [confirmReset, setConfirmReset] = useState(false);
  const titleOf = (id: CommandId) => keymap.definition(id)?.title ?? id;
  const shown = categories(commands.filter((command) => matchesSearch(keymap, command.id, search)));

  if (!loaded) {
    return null;
  }

  const record = (id: CommandId, event: KeyboardEvent) => {
    event.preventDefault();
    event.stopPropagation();
    const chord = chordOf(event.nativeEvent);
    if (chord === null) {
      return;
    }
    setRecording(null);
    if (chord === 'Escape' || keymap.keys(id).includes(chord)) {
      return;
    }
    const others = keymap.commandsOf(chord).filter((other) => other !== id);
    if (others.length > 0) {
      setConflict({ id, chord, others });
    } else {
      save(assignChord(keymap, id, chord));
    }
  };

  return (
    <section aria-labelledby="shortcuts-heading" className="flex flex-col gap-3">
      <div className="flex items-center gap-2">
        <h2 id="shortcuts-heading" className="flex-1 text-base font-semibold">
          Keyboard shortcuts
        </h2>
        {confirmReset ? (
          <span className="flex items-center gap-2 text-small">
            Reset every shortcut to its default?
            <button
              type="button"
              className={buttonClass}
              onClick={() => {
                setConfirmReset(false);
                save(noOverrides);
              }}
            >
              Reset all
            </button>
            <button
              type="button"
              className={buttonClass}
              onClick={() => {
                setConfirmReset(false);
              }}
            >
              Cancel
            </button>
          </span>
        ) : (
          <button
            type="button"
            className={buttonClass}
            disabled={Object.keys(overrides).length === 0}
            onClick={() => {
              setConfirmReset(true);
            }}
          >
            Reset all…
          </button>
        )}
      </div>
      <input
        type="search"
        aria-label="Search shortcuts"
        placeholder="Search by command or key"
        className="h-7 rounded-ui border border-border bg-bg px-2"
        value={search}
        onChange={(event) => {
          setSearch(event.target.value);
        }}
      />
      <p className="text-small text-muted">
        When Burl runs in a web browser (<code className="font-mono">--browser</code>), the browser may keep
        some shortcuts for itself, such as Ctrl+Tab, Ctrl+W and Ctrl+Shift+T.
      </p>
      {error !== null && <ErrorMessage error={error} />}
      <table className="w-full table-fixed border-collapse">
        <colgroup>
          <col className="w-2/5" />
          <col />
          <col className="w-20" />
        </colgroup>
        <thead className="sr-only">
          <tr>
            <th scope="col">Command</th>
            <th scope="col">Shortcuts</th>
            <th scope="col">Changes</th>
          </tr>
        </thead>
        {shown.map(([category, definitions]) => (
          <tbody key={category}>
            <tr>
              <th
                scope="colgroup"
                colSpan={3}
                className="pt-3 pb-1 text-left text-small font-semibold tracking-[0.04em] text-muted uppercase"
              >
                {category}
              </th>
            </tr>
            {definitions.map((definition) => {
              const keys = keymap.keys(definition.id);
              const conflicts = keymap.conflicts(definition.id);
              return (
                <tr key={definition.id} className="border-t border-border align-top hover:bg-hover">
                  <th scope="row" className="py-1 pr-2 text-left font-normal">
                    {definition.title}
                    {conflicts.length > 0 && (
                      <span className="block text-small text-del-strong">
                        Also the shortcut of {conflicts.map(titleOf).join(', ')}
                      </span>
                    )}
                  </th>
                  <td className="py-1">
                    <span className="flex flex-wrap items-center gap-1">
                      {keys.map((chord) => (
                        <span
                          key={chord}
                          className="flex h-5 items-center gap-0.5 rounded-ui border border-border bg-panel pl-1.5 font-mono text-small"
                        >
                          <kbd>{chord}</kbd>
                          <button
                            type="button"
                            aria-label={`Remove ${chord} from ${definition.title}`}
                            className="flex size-4 items-center justify-center rounded-ui text-muted hover:bg-hover hover:text-text"
                            onClick={() => {
                              save(removeChord(keymap, definition.id, chord));
                            }}
                          >
                            <CloseIcon />
                          </button>
                        </span>
                      ))}
                      {recording === definition.id ? (
                        <input
                          readOnly
                          autoFocus
                          aria-label={`New shortcut for ${definition.title}`}
                          value="Press a key combination (Esc cancels)"
                          className="h-5 w-64 rounded-ui border border-accent bg-bg px-1 text-small text-muted"
                          onKeyDown={(event) => {
                            record(definition.id, event);
                          }}
                          onBlur={() => {
                            setRecording(null);
                          }}
                        />
                      ) : (
                        <button
                          type="button"
                          aria-label={`Add a shortcut to ${definition.title}`}
                          title="Add a shortcut"
                          disabled={keys.length >= maxCombinations}
                          className="flex h-5 w-6 items-center justify-center rounded-ui border border-dashed border-border text-muted hover:bg-panel hover:text-text disabled:opacity-40"
                          onClick={() => {
                            setConflict(null);
                            setRecording(definition.id);
                          }}
                        >
                          +
                        </button>
                      )}
                    </span>
                    {conflict?.id === definition.id && (
                      <div
                        role="alert"
                        className="mt-1 flex flex-wrap items-center gap-2 rounded-ui border border-border bg-mod-bg p-1.5 text-small"
                      >
                        <span className="min-w-0 flex-1">
                          <kbd className="font-mono">{conflict.chord}</kbd> is the shortcut of{' '}
                          {conflict.others.map(titleOf).join(', ')}. Use it for {definition.title} instead?
                        </span>
                        <button
                          type="button"
                          autoFocus
                          className={buttonClass}
                          onClick={() => {
                            save(assignChord(keymap, conflict.id, conflict.chord));
                            setConflict(null);
                          }}
                        >
                          Replace
                        </button>
                        <button
                          type="button"
                          className={buttonClass}
                          onClick={() => {
                            setConflict(null);
                          }}
                        >
                          Cancel
                        </button>
                      </div>
                    )}
                  </td>
                  <td className="py-1 text-right">
                    {keymap.isChanged(definition.id) && (
                      <button
                        type="button"
                        aria-label={`Reset ${definition.title}`}
                        title={`Default: ${definition.keys.join(', ') || 'none'}`}
                        className="text-small text-accent hover:underline"
                        onClick={() => {
                          save(keymap.withDefaults(definition.id));
                        }}
                      >
                        Reset
                      </button>
                    )}
                  </td>
                </tr>
              );
            })}
          </tbody>
        ))}
      </table>
      {shown.length === 0 && <p className="text-muted">No command matches “{search}”.</p>}
    </section>
  );
}
