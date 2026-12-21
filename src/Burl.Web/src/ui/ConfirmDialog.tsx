import { useEffect, useRef, type KeyboardEvent, type ReactNode } from 'react';

const buttonClass = 'h-7 rounded-ui border border-border px-3 hover:bg-hover disabled:text-muted';

/**
 * Asks before an action. Cancel has the focus, so Enter alone changes nothing; Escape cancels. A destructive action's
 * button is drawn in the deletion colour.
 */
export function ConfirmDialog({
  title,
  children,
  confirmLabel,
  destructive = false,
  onConfirm,
  onCancel,
}: {
  title: string;
  children: ReactNode;
  confirmLabel: string;
  destructive?: boolean;
  onConfirm: () => void;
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
        aria-labelledby="confirm-title"
        aria-describedby="confirm-detail"
        className="flex w-[480px] max-w-[calc(100vw-2rem)] flex-col gap-2 rounded-ui border border-border bg-panel p-4 shadow-lg"
        onKeyDown={onKeyDown}
      >
        <h2 id="confirm-title" className="font-semibold">
          {title}
        </h2>
        <div id="confirm-detail" className="flex flex-col gap-1">
          {children}
        </div>
        <div className="mt-2 flex justify-end gap-2">
          <button
            type="button"
            className={`${buttonClass} ${destructive ? 'border-del-strong bg-del-bg' : 'border-accent bg-accent text-accent-text hover:bg-accent'}`}
            onClick={onConfirm}
          >
            {confirmLabel}
          </button>
          <button ref={cancel} type="button" className={buttonClass} onClick={onCancel}>
            Cancel
          </button>
        </div>
      </div>
    </div>
  );
}
