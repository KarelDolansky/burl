import { useEffect, useRef, type KeyboardEvent, type ReactNode } from 'react';

const buttonClass = 'h-7 rounded-ui border border-border px-3 hover:bg-hover disabled:text-muted';

/** One answer of a {@link ChoiceDialog}. */
export interface Choice {
  label: string;
  onSelect: () => void;
  /** Drawn in the deletion colour instead of the accent colour. */
  destructive?: boolean;
}

/**
 * Asks how to go on, with one button per choice. Cancel has the focus, so Enter alone changes nothing; Escape
 * cancels. The first choice is drawn as the primary one.
 */
export function ChoiceDialog({
  title,
  children,
  choices,
  onCancel,
}: {
  title: string;
  children: ReactNode;
  choices: readonly Choice[];
  onCancel: () => void;
}) {
  const cancel = useRef<HTMLButtonElement>(null);

  useEffect(() => {
    cancel.current?.focus();
  }, []);

  const onKeyDown = (event: KeyboardEvent) => {
    if (event.key === 'Escape') {
      event.preventDefault();
      onCancel();
    }
  };

  return (
    <div className="fixed inset-0 z-50 flex items-start justify-center bg-black/30 pt-[18vh]">
      <div
        role="alertdialog"
        aria-modal="true"
        aria-labelledby="choice-title"
        aria-describedby="choice-detail"
        className="flex w-[480px] max-w-[calc(100vw-2rem)] flex-col gap-2 rounded-ui border border-border bg-panel p-4 shadow-lg"
        onKeyDown={onKeyDown}
      >
        <h2 id="choice-title" className="font-semibold">
          {title}
        </h2>
        <div id="choice-detail" className="flex flex-col gap-1">
          {children}
        </div>
        <div className="mt-2 flex justify-end gap-2">
          {choices.map((choice, index) => (
            <button
              key={choice.label}
              type="button"
              className={`${buttonClass} ${
                choice.destructive === true
                  ? 'border-del-strong bg-del-bg'
                  : index === 0
                    ? 'border-accent bg-accent text-accent-text hover:bg-accent'
                    : ''
              }`}
              onClick={choice.onSelect}
            >
              {choice.label}
            </button>
          ))}
          <button ref={cancel} type="button" className={buttonClass} onClick={onCancel}>
            Cancel
          </button>
        </div>
      </div>
    </div>
  );
}
