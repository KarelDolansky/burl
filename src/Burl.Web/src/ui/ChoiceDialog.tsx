import { useEffect, useRef, type ReactNode } from 'react';
import { Modal } from './Modal';
import { visibleText } from './visibleText';

const buttonClass = 'h-7 rounded-ui border border-border px-3 hover:bg-hover disabled:text-muted';

/** One answer of a {@link ChoiceDialog}. */
export interface Choice {
  label: string;
  onSelect: () => void;
  /** Drawn in the deletion colour instead of the accent colour. */
  destructive?: boolean;
  /** Cannot be chosen yet. */
  disabled?: boolean;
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

  return (
    <Modal role="alertdialog" labelledBy="choice-title" describedBy="choice-detail" onDismiss={onCancel}>
      <h2 id="choice-title" className="font-semibold">
        {visibleText(title)}
      </h2>
      <div id="choice-detail" className="flex flex-col gap-1">
        {children}
      </div>
      <div className="mt-2 flex justify-end gap-2">
        {choices.map((choice, index) => (
          <button
            key={choice.label}
            type="button"
            disabled={choice.disabled}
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
    </Modal>
  );
}
