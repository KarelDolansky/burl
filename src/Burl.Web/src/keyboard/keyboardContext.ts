import { createContext } from 'react';
import { commands, type CommandId } from './commands';
import { Keymap, noOverrides } from './keymap';

export interface KeyboardContextValue {
  keymap: Keymap;
  /** Makes `run` the command's handler until the returned function is called; the latest registration wins. */
  register: (id: CommandId, run: () => void) => () => void;
}

/** Outside a `KeyboardProvider` (component tests) commands show their default keys and nothing listens for them. */
export const KeyboardContext = createContext<KeyboardContextValue>({
  keymap: new Keymap(commands, noOverrides),
  register: () => () => undefined,
});
