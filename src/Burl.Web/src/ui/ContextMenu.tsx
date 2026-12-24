import { useEffect, useLayoutEffect, useRef, useState, type KeyboardEvent } from 'react';
import { visibleText } from './visibleText';

export interface MenuAction {
  label: string;
  onSelect: () => void;
  disabled?: boolean;
  /** Why the action is disabled, or more detail. */
  title?: string;
}

const margin = 4;

/**
 * Context menu at a viewport position, kept inside the window. Arrow keys, Home and End move between actions;
 * disabled actions stay focusable, so their reason can be read. Escape, Tab, a click outside or leaving the window
 * close it.
 */
export function ContextMenu({
  x,
  y,
  label,
  actions,
  onClose,
}: {
  x: number;
  y: number;
  label: string;
  actions: MenuAction[];
  onClose: () => void;
}) {
  const menu = useRef<HTMLDivElement>(null);
  const [position, setPosition] = useState({ left: x, top: y });

  useLayoutEffect(() => {
    const element = menu.current;
    if (element === null) {
      return;
    }
    const { width, height } = element.getBoundingClientRect();
    setPosition({
      left: Math.max(margin, Math.min(x, window.innerWidth - width - margin)),
      top: Math.max(margin, Math.min(y, window.innerHeight - height - margin)),
    });
    element.querySelector<HTMLButtonElement>('[role="menuitem"]')?.focus();
  }, [x, y]);

  useEffect(() => {
    const onPointerDown = (event: PointerEvent) => {
      if (!(event.target instanceof Node) || menu.current?.contains(event.target) !== true) {
        onClose();
      }
    };
    window.addEventListener('pointerdown', onPointerDown, true);
    window.addEventListener('blur', onClose);
    window.addEventListener('resize', onClose);
    return () => {
      window.removeEventListener('pointerdown', onPointerDown, true);
      window.removeEventListener('blur', onClose);
      window.removeEventListener('resize', onClose);
    };
  }, [onClose]);

  const onKeyDown = (event: KeyboardEvent) => {
    const items = [...(menu.current?.querySelectorAll<HTMLButtonElement>('[role="menuitem"]') ?? [])];
    const current = items.findIndex((item) => item === document.activeElement);
    const targets: Record<string, number> = {
      ArrowDown: (current + 1) % items.length,
      ArrowUp: (current - 1 + items.length) % items.length,
      Home: 0,
      End: items.length - 1,
    };
    const target = targets[event.key];
    if (target !== undefined) {
      event.preventDefault();
      items[target]?.focus();
    } else if (event.key === 'Escape' || event.key === 'Tab') {
      event.preventDefault();
      onClose();
    }
  };

  return (
    <div
      ref={menu}
      role="menu"
      aria-label={label}
      style={position}
      className="fixed z-50 max-w-[min(30rem,calc(100vw-8px))] min-w-48 rounded-ui border border-border bg-panel py-1 shadow-lg"
      onKeyDown={onKeyDown}
      onContextMenu={(event) => {
        event.preventDefault();
      }}
    >
      {actions.map((action, index) => (
        <button
          key={`${String(index)}:${action.label}`}
          type="button"
          role="menuitem"
          aria-disabled={action.disabled}
          title={action.title}
          className="flex h-row w-full items-center px-pad text-left outline-none hover:bg-hover focus-visible:bg-select aria-disabled:text-muted"
          onClick={() => {
            if (action.disabled === true) {
              return;
            }
            onClose();
            action.onSelect();
          }}
        >
          <span className="truncate">{visibleText(action.label)}</span>
        </button>
      ))}
    </div>
  );
}
