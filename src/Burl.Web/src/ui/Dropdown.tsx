import { useEffect, useId, useRef, useState, type ReactNode } from 'react';

/**
 * A button that opens a panel below it. Escape, a click outside or leaving the window close the panel; the focus
 * returns to the button.
 */
export function Dropdown({
  label,
  active,
  title,
  icon,
  align = 'left',
  children,
}: {
  label: string;
  /** What the button opens differs from its default, for example a filter that is set. */
  active: boolean;
  title?: string;
  /** Shown instead of the label, which stays the accessible name. */
  icon?: ReactNode;
  /** The edge of the button the panel lines up with. */
  align?: 'left' | 'right';
  children: (close: () => void) => ReactNode;
}) {
  const [open, setOpen] = useState(false);
  const id = useId();
  const buttonId = useId();
  const root = useRef<HTMLDivElement>(null);

  useEffect(() => {
    if (!open) {
      return;
    }
    const onPointerDown = (event: PointerEvent) => {
      if (!(event.target instanceof Node) || root.current?.contains(event.target) !== true) {
        setOpen(false);
      }
    };
    const onBlur = () => {
      setOpen(false);
    };
    window.addEventListener('pointerdown', onPointerDown, true);
    window.addEventListener('blur', onBlur);
    return () => {
      window.removeEventListener('pointerdown', onPointerDown, true);
      window.removeEventListener('blur', onBlur);
    };
  }, [open]);

  const close = () => {
    setOpen(false);
    document.getElementById(buttonId)?.focus();
  };

  return (
    <div
      ref={root}
      className="relative"
      onKeyDown={(event) => {
        if (open && event.key === 'Escape') {
          event.preventDefault();
          event.stopPropagation();
          close();
        }
      }}
    >
      <button
        id={buttonId}
        type="button"
        aria-expanded={open}
        aria-controls={open ? id : undefined}
        aria-label={icon === undefined ? undefined : label}
        title={title}
        className={`flex h-6 items-center gap-1 rounded-ui border px-2 ${
          active ? 'border-accent bg-select text-text' : 'border-border hover:bg-hover'
        }`}
        onClick={() => {
          setOpen((current) => !current);
        }}
      >
        {icon ?? label}
        <span aria-hidden="true" className="text-muted">
          ▾
        </span>
      </button>
      {open && (
        <div
          id={id}
          role="dialog"
          aria-label={label}
          className={`absolute top-7 z-40 w-[23em] rounded-ui border border-border bg-panel p-2 shadow-lg ${
            align === 'left' ? 'left-0' : 'right-0'
          }`}
        >
          {children(close)}
        </div>
      )}
    </div>
  );
}
