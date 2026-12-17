import { useContext, useLayoutEffect, useRef } from 'react';
import type { CommandId } from './commands';
import { KeyboardContext } from './keyboardContext';
import type { Keymap } from './keymap';

/** The current key combinations of every command. */
export function useKeymap(): Keymap {
  return useContext(KeyboardContext).keymap;
}

/**
 * Runs `run` when the command's shortcut is pressed, while this component is mounted and `enabled` is true. The
 * handler is updated when React commits, so a key press right after a render already sees what that render shows.
 */
export function useCommand(id: CommandId, run: () => void, enabled = true): void {
  const { register } = useContext(KeyboardContext);
  const latest = useRef(run);
  useLayoutEffect(() => {
    latest.current = run;
  });
  useLayoutEffect(
    () =>
      enabled
        ? register(id, () => {
            latest.current();
          })
        : undefined,
    [register, id, enabled],
  );
}
