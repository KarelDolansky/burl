import { useCallback, useLayoutEffect, useMemo, useRef, type ReactNode } from 'react';
import { belongsToTextField, chordOf } from './chords';
import { commands, type CommandId } from './commands';
import { KeyboardContext, type KeyboardContextValue } from './keyboardContext';
import { Keymap, type ShortcutOverrides } from './keymap';

const nonTextInputs = new Set([
  'button',
  'checkbox',
  'color',
  'file',
  'image',
  'radio',
  'range',
  'reset',
  'submit',
]);

/** Shortest time between two runs of a command whose keys are held. */
const repeatMs = 120;

function isTextField(target: EventTarget | null): boolean {
  return (
    target instanceof HTMLElement &&
    (target.isContentEditable ||
      target instanceof HTMLTextAreaElement ||
      target instanceof HTMLSelectElement ||
      (target instanceof HTMLInputElement && !nonTextInputs.has(target.type)))
  );
}

/**
 * The one listener for global shortcuts: a key press runs the handler of the first command bound to its combination
 * that has one. Presses a component already handled (`defaultPrevented`) and plain typing in text fields are left
 * alone. While a modal dialog is open a bound combination does nothing, not even what the browser would do with it.
 * Held keys repeat a command a few times a second: many commands open a view, and WebKit allows 100 changes of the
 * address in 10 seconds.
 */
export function KeyboardProvider({
  overrides,
  children,
}: {
  overrides: ShortcutOverrides;
  children: ReactNode;
}) {
  const keymap = useMemo(() => new Keymap(commands, overrides), [overrides]);
  const handlers = useRef(new Map<CommandId, (() => void)[]>());
  const modals = useRef(0);
  const lastRun = useRef(Number.NEGATIVE_INFINITY);

  const register = useCallback((id: CommandId, run: () => void) => {
    const entry = () => {
      run();
    };
    handlers.current.set(id, [...(handlers.current.get(id) ?? []), entry]);
    return () => {
      handlers.current.set(
        id,
        (handlers.current.get(id) ?? []).filter((candidate) => candidate !== entry),
      );
    };
  }, []);

  const handlerOf = useCallback(
    (id: CommandId) =>
      keymap.definition(id)?.scope === 'global' ? handlers.current.get(id)?.at(-1) : undefined,
    [keymap],
  );

  const isAvailable = useCallback((id: CommandId) => handlerOf(id) !== undefined, [handlerOf]);

  const run = useCallback(
    (id: CommandId) => {
      const handler = handlerOf(id);
      handler?.();
      return handler !== undefined;
    },
    [handlerOf],
  );

  const enterModal = useCallback(() => {
    modals.current += 1;
    return () => {
      modals.current -= 1;
    };
  }, []);

  useLayoutEffect(() => {
    const onKeyDown = (event: KeyboardEvent) => {
      if (event.defaultPrevented || event.isComposing) {
        return;
      }
      const chord = chordOf(event);
      if (chord === null || (belongsToTextField(chord) && isTextField(event.target))) {
        return;
      }
      for (const id of keymap.commandsOf(chord)) {
        const handler = handlerOf(id);
        if (handler !== undefined) {
          event.preventDefault();
          const now = performance.now();
          if (modals.current === 0 && !(event.repeat && now - lastRun.current < repeatMs)) {
            lastRun.current = now;
            handler();
          }
          return;
        }
      }
    };
    window.addEventListener('keydown', onKeyDown);
    return () => {
      window.removeEventListener('keydown', onKeyDown);
    };
  }, [keymap, handlerOf]);

  const value = useMemo<KeyboardContextValue>(
    () => ({ keymap, register, isAvailable, run, enterModal }),
    [keymap, register, isAvailable, run, enterModal],
  );
  return <KeyboardContext value={value}>{children}</KeyboardContext>;
}
