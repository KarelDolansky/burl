import { useContext, useLayoutEffect, useRef, type KeyboardEvent, type ReactNode } from 'react';
import { KeyboardContext } from '../keyboard/keyboardContext';
import { useReturnFocus } from './useReturnFocus';

const focusable =
  'a[href], button:not(:disabled), input:not(:disabled), select:not(:disabled), textarea:not(:disabled), [tabindex]:not([tabindex="-1"])';

const layouts = {
  /** A question with buttons. */
  dialog: {
    backdrop: 'pt-[18vh]',
    panel: 'max-h-[calc(82vh-1rem)] gap-2 overflow-y-auto p-4 wrap-break-word',
  },
  /** A search box over a list, which a click beside it closes. */
  picker: {
    backdrop: 'pt-[12vh]',
    panel: 'max-h-[70vh] overflow-hidden',
  },
} as const;

/** Moves the focus inside `panel` from its last element to the first and back. */
function wrapFocus(event: KeyboardEvent, panel: HTMLElement): void {
  const elements = [...panel.querySelectorAll<HTMLElement>(focusable)];
  const first = elements[0];
  const last = elements.at(-1);
  if (first === undefined || last === undefined) {
    event.preventDefault();
    return;
  }
  const leaving = event.shiftKey ? [first, panel] : [last];
  const active = document.activeElement;
  if (!(active instanceof HTMLElement) || !panel.contains(active) || leaving.includes(active)) {
    event.preventDefault();
    (event.shiftKey ? last : first).focus();
  }
}

/**
 * The frame of every modal dialog. While it is open, global shortcuts do nothing, so the window behind it (its
 * repository tab included) stays what the dialog was opened for, and Tab stays inside. Escape calls `onDismiss`;
 * without it the dialog cannot be dismissed (it is busy). When it closes, the focus returns to where it was.
 */
export function Modal({
  layout = 'dialog',
  role = 'dialog',
  width = 'w-[480px]',
  label,
  labelledBy,
  describedBy,
  onDismiss,
  onKeyDown,
  children,
}: {
  layout?: keyof typeof layouts;
  role?: 'dialog' | 'alertdialog';
  /** Tailwind class of the panel's width. */
  width?: string;
  label?: string;
  labelledBy?: string;
  describedBy?: string;
  onDismiss: (() => void) | undefined;
  /** Keys of the dialog itself; a key it handles (`preventDefault`) does nothing else. */
  onKeyDown?: (event: KeyboardEvent) => void;
  children: ReactNode;
}) {
  const panel = useRef<HTMLDivElement>(null);
  const { enterModal } = useContext(KeyboardContext);
  useLayoutEffect(() => enterModal(), [enterModal]);
  useReturnFocus(panel);
  const { backdrop, panel: panelClass } = layouts[layout];

  return (
    <div
      className={`fixed inset-0 z-50 flex items-start justify-center bg-black/30 ${backdrop}`}
      onMouseDown={(event) => {
        if (event.target === event.currentTarget) {
          // The focus stays in the dialog, whose keys would not work without it.
          event.preventDefault();
          if (layout === 'picker') {
            onDismiss?.();
          }
        }
      }}
    >
      <div
        ref={panel}
        tabIndex={-1}
        role={role}
        aria-modal="true"
        aria-label={label}
        aria-labelledby={labelledBy}
        aria-describedby={describedBy}
        className={`flex ${width} max-w-[calc(100vw-2rem)] flex-col rounded-ui border border-border bg-panel shadow-lg outline-none ${panelClass}`}
        onKeyDown={(event) => {
          onKeyDown?.(event);
          if (event.defaultPrevented) {
            return;
          }
          if (event.key === 'Escape') {
            event.preventDefault();
            onDismiss?.();
          } else if (event.key === 'Tab' && panel.current !== null) {
            wrapFocus(event, panel.current);
          }
        }}
      >
        {children}
      </div>
    </div>
  );
}
