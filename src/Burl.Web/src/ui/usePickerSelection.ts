import { useState, type KeyboardEvent } from 'react';

const steps: Record<string, number> = { ArrowDown: 1, ArrowUp: -1, PageDown: 10, PageUp: -10 };

/**
 * The option that Enter chooses in a picker: the first one until the user moves to another with the keys or the mouse.
 * That one stays when the list changes under it, for example because a fetch in the background brought a new branch;
 * when it is gone, the option in its place is taken.
 */
export function usePickerSelection<T>(options: readonly T[], keyOf: (option: T) => string) {
  const [moved, setMoved] = useState<{ key: string; index: number } | null>(null);
  const found = moved === null ? 0 : options.findIndex((option) => keyOf(option) === moved.key);
  const current = Math.min(found < 0 ? (moved?.index ?? 0) : found, options.length - 1);

  const moveTo = (index: number) => {
    const option = options[index];
    if (option !== undefined && (index !== current || moved?.key !== keyOf(option))) {
      setMoved({ key: keyOf(option), index });
    }
  };

  return {
    /** Index of the option, or -1 without any. */
    current,
    moveTo,
    /** Moves with an arrow or page key; says whether it was one. */
    moveWithKey: (event: KeyboardEvent): boolean => {
      const step = steps[event.key];
      if (step === undefined) {
        return false;
      }
      event.preventDefault();
      moveTo(Math.max(0, Math.min(current + step, options.length - 1)));
      return true;
    },
    /** Goes back to the first option, for a new search text. */
    reset: () => {
      setMoved(null);
    },
  };
}
