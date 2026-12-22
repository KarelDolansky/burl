import { createContext } from 'react';
import { commands, type CommandId } from './commands';
import { Keymap, noOverrides } from './keymap';

export interface KeyboardContextValue {
  keymap: Keymap;
  /** Makes `run` the command's handler until the returned function is called; the latest registration wins. */
  register: (id: CommandId, run: () => void) => () => void;
  /** Whether a global command has a handler now. */
  isAvailable: (id: CommandId) => boolean;
  /** Runs a global command's handler, as its shortcut would; returns false when it has none. */
  run: (id: CommandId) => boolean;
  /** Turns the global shortcuts off until the returned function is called; a modal dialog is open meanwhile. */
  enterModal: () => () => void;
}

/** Outside a `KeyboardProvider` (component tests) commands show their default keys and nothing listens for them. */
export const KeyboardContext = createContext<KeyboardContextValue>({
  keymap: new Keymap(commands, noOverrides),
  register: () => () => undefined,
  isAvailable: () => false,
  run: () => false,
  enterModal: () => () => undefined,
});
