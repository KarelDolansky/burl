import { useContext, useEffect, useId, useMemo, useRef, useState, type KeyboardEvent } from 'react';
import type { CommandDefinition } from '../keyboard/commands';
import { KeyboardContext } from '../keyboard/keyboardContext';
import { useCommand } from '../keyboard/useCommand';
import { PathIndex } from '../quickOpen/pathIndex';

const paletteCommand = 'app.commandPalette';

/** The text a command is found by: its category and title. */
function labelOf(definition: CommandDefinition): string {
  return `${definition.category}: ${definition.title}`;
}

/**
 * Command palette (`Ctrl+K`): every command that can run here, with its shortcut, found by a fuzzy search over
 * category and title. Enter runs the command as its shortcut would.
 */
export function CommandPalette() {
  const [open, setOpen] = useState(false);
  useCommand(paletteCommand, () => {
    setOpen(true);
  });
  return open ? (
    <PaletteDialog
      onClose={() => {
        setOpen(false);
      }}
    />
  ) : null;
}

function PaletteDialog({ onClose }: { onClose: () => void }) {
  const id = useId();
  const input = useRef<HTMLInputElement>(null);
  const { keymap, isAvailable, run } = useContext(KeyboardContext);
  const [query, setQuery] = useState('');
  const [active, setActive] = useState(0);
  const [available] = useState(() =>
    keymap.commands.filter((definition) => definition.id !== paletteCommand && isAvailable(definition.id)),
  );
  const index = useMemo(() => {
    const created = new PathIndex();
    created.replace(available.map(labelOf));
    return created;
  }, [available]);
  const shown = useMemo(() => {
    if (query.trim() === '') {
      return available;
    }
    const byLabel = new Map(available.map((definition) => [labelOf(definition), definition]));
    return index.search(query, available.length).matches.flatMap((match) => byLabel.get(match.path) ?? []);
  }, [available, index, query]);
  const current = Math.min(active, shown.length - 1);

  useEffect(() => {
    input.current?.focus();
  }, []);

  useEffect(() => {
    document.getElementById(`${id}-option-${String(current)}`)?.scrollIntoView({ block: 'nearest' });
  }, [id, current]);

  const choose = (definition: CommandDefinition | undefined) => {
    if (definition !== undefined) {
      onClose();
      run(definition.id);
    }
  };

  const onKeyDown = (event: KeyboardEvent) => {
    const targets: Record<string, number> = {
      ArrowDown: current + 1,
      ArrowUp: current - 1,
      PageDown: current + 10,
      PageUp: current - 10,
    };
    const target = targets[event.key];
    if (target !== undefined) {
      event.preventDefault();
      setActive(Math.max(0, Math.min(target, shown.length - 1)));
    } else if (event.key === 'Enter') {
      event.preventDefault();
      choose(shown[current]);
    } else if (event.key === 'Escape') {
      event.preventDefault();
      onClose();
    }
  };

  return (
    <div
      className="fixed inset-0 z-50 flex items-start justify-center bg-black/30 pt-[12vh]"
      onMouseDown={(event) => {
        if (event.target === event.currentTarget) {
          onClose();
        }
      }}
    >
      <div
        role="dialog"
        aria-modal="true"
        aria-label="Commands"
        className="flex max-h-[70vh] w-[560px] max-w-[calc(100vw-2rem)] flex-col overflow-hidden rounded-ui border border-border bg-panel shadow-lg"
        onKeyDown={onKeyDown}
      >
        <div className="border-b border-border p-pad">
          <input
            ref={input}
            role="combobox"
            aria-expanded="true"
            aria-controls={`${id}-list`}
            aria-activedescendant={shown.length === 0 ? undefined : `${id}-option-${String(current)}`}
            aria-label="Command"
            placeholder="Type a command"
            className="w-full rounded-ui border border-border bg-bg px-2 py-1 outline-none focus-visible:border-focus"
            value={query}
            onChange={(event) => {
              setQuery(event.target.value);
              setActive(0);
            }}
          />
        </div>
        <div
          id={`${id}-list`}
          role="listbox"
          aria-label="Commands"
          className="min-h-0 flex-1 overflow-y-auto py-1"
        >
          {shown.length === 0 && <p className="px-pad py-1 text-muted">No command matches.</p>}
          {shown.map((definition, optionIndex) => (
            <div
              key={definition.id}
              id={`${id}-option-${String(optionIndex)}`}
              role="option"
              aria-selected={optionIndex === current}
              className={`flex h-row cursor-default items-center gap-2 px-pad ${
                optionIndex === current ? 'bg-select' : 'hover:bg-hover'
              }`}
              onMouseMove={() => {
                setActive(optionIndex);
              }}
              onClick={() => {
                choose(definition);
              }}
            >
              <span className="shrink-0 text-muted">{definition.category}:</span>
              <span className="truncate">{definition.title}</span>
              <span className="ml-auto flex shrink-0 gap-1">
                {keymap.keys(definition.id).map((chord) => (
                  <kbd
                    key={chord}
                    className="rounded-ui border border-border bg-bg px-1.5 font-mono text-small text-muted"
                  >
                    {chord}
                  </kbd>
                ))}
              </span>
            </div>
          ))}
        </div>
      </div>
    </div>
  );
}
