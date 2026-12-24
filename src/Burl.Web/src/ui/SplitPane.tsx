import { useCallback, useRef, useState, type KeyboardEvent, type PointerEvent, type ReactNode } from 'react';

const minWidth = 160;
const keyboardStep = 16;

function readWidth(storageKey: string, fallback: number): number {
  const stored = Number(localStorage.getItem(storageKey));
  return Number.isFinite(stored) && stored >= minWidth ? stored : fallback;
}

/**
 * Two panes side by side; the divider is dragged (or moved with arrow keys) and the width of the `fixed` pane is
 * remembered, while the other pane takes the rest.
 */
export function SplitPane({
  storageKey,
  defaultWidth,
  fixed = 'left',
  left,
  right,
}: {
  storageKey: string;
  defaultWidth: number;
  /** The pane whose width is set by the divider. */
  fixed?: 'left' | 'right';
  left: ReactNode;
  right: ReactNode;
}) {
  const [width, setWidth] = useState(() => readWidth(storageKey, defaultWidth));
  const container = useRef<HTMLDivElement>(null);

  const commit = useCallback(
    (next: number) => {
      const maxWidth = (container.current?.clientWidth ?? Number.POSITIVE_INFINITY) - minWidth;
      const clamped = Math.round(Math.max(minWidth, Math.min(next, maxWidth)));
      setWidth(clamped);
      localStorage.setItem(storageKey, String(clamped));
    },
    [storageKey],
  );

  const startDrag = (event: PointerEvent<HTMLDivElement>) => {
    const divider = event.currentTarget;
    divider.setPointerCapture(event.pointerId);
    const bounds = container.current?.getBoundingClientRect();
    const move = (moveEvent: globalThis.PointerEvent) => {
      commit(
        fixed === 'left' ? moveEvent.clientX - (bounds?.left ?? 0) : (bounds?.right ?? 0) - moveEvent.clientX,
      );
    };
    const stop = () => {
      divider.removeEventListener('pointermove', move);
      divider.removeEventListener('pointerup', stop);
    };
    divider.addEventListener('pointermove', move);
    divider.addEventListener('pointerup', stop);
  };

  const onKeyDown = (event: KeyboardEvent<HTMLDivElement>) => {
    if (event.key === 'ArrowLeft' || event.key === 'ArrowRight') {
      event.preventDefault();
      const step = (event.key === 'ArrowLeft' ? -keyboardStep : keyboardStep) * (fixed === 'left' ? 1 : -1);
      commit(width + step);
    }
  };

  return (
    <div ref={container} className="flex min-h-0 min-w-0 flex-1">
      <div
        className={`flex min-h-0 flex-col ${fixed === 'left' ? 'shrink-0' : 'min-w-0 flex-1'}`}
        style={fixed === 'left' ? { width } : undefined}
      >
        {left}
      </div>
      <div
        role="separator"
        aria-orientation="vertical"
        aria-valuenow={width}
        aria-label="Resize panes"
        tabIndex={0}
        className="relative w-0 shrink-0 cursor-col-resize border-l border-border before:absolute before:inset-y-0 before:-right-1 before:-left-1.25 before:content-[''] hover:border-accent"
        onPointerDown={startDrag}
        onKeyDown={onKeyDown}
      />
      <div
        className={`flex min-h-0 flex-col ${fixed === 'right' ? 'shrink-0' : 'min-w-0 flex-1'}`}
        style={fixed === 'right' ? { width } : undefined}
      >
        {right}
      </div>
    </div>
  );
}
