import type { CommandId } from './commands';
import { useCommand } from './useCommand';

/** `useCommand` as an element, for commands registered in a list. */
export function CommandHandler({
  id,
  run,
  enabled = true,
}: {
  id: CommandId;
  run: () => void;
  enabled?: boolean;
}) {
  useCommand(id, run, enabled);
  return null;
}
