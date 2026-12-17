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
 * alone.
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
        const run = keymap.definition(id)?.scope === 'global' ? handlers.current.get(id)?.at(-1) : undefined;
        if (run !== undefined) {
          event.preventDefault();
          run();
          return;
        }
      }
    };
    window.addEventListener('keydown', onKeyDown);
    return () => {
      window.removeEventListener('keydown', onKeyDown);
    };
  }, [keymap]);

  const value = useMemo<KeyboardContextValue>(() => ({ keymap, register }), [keymap, register]);
  return <KeyboardContext value={value}>{children}</KeyboardContext>;
}
