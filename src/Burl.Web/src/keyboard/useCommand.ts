import { useContext, useEffect, useRef } from 'react';
import type { CommandId } from './commands';
import { KeyboardContext } from './keyboardContext';
import type { Keymap } from './keymap';

/** The current key combinations of every command. */
export function useKeymap(): Keymap {
  return useContext(KeyboardContext).keymap;
}

/** Runs `run` when the command's shortcut is pressed, while this component is mounted and `enabled` is true. */
export function useCommand(id: CommandId, run: () => void, enabled = true): void {
  const { register } = useContext(KeyboardContext);
  const latest = useRef(run);
  useEffect(() => {
    latest.current = run;
  });
  useEffect(
    () =>
      enabled
        ? register(id, () => {
            latest.current();
          })
        : undefined,
    [register, id, enabled],
  );
}
