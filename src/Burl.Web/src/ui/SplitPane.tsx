import { useCallback, useRef, useState, type KeyboardEvent, type PointerEvent, type ReactNode } from 'react';

const minWidth = 160;
const keyboardStep = 16;

function readWidth(storageKey: string, fallback: number): number {
  const stored = Number(localStorage.getItem(storageKey));
  return Number.isFinite(stored) && stored >= minWidth ? stored : fallback;
}

/** Two panes side by side; the divider is dragged (or moved with arrow keys) and the width is remembered. */
export function SplitPane({
  storageKey,
  defaultWidth,
  left,
  right,
}: {
  storageKey: string;
  defaultWidth: number;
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
    const left = container.current?.getBoundingClientRect().left ?? 0;
    const move = (moveEvent: globalThis.PointerEvent) => {
      commit(moveEvent.clientX - left);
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
      commit(width + (event.key === 'ArrowLeft' ? -keyboardStep : keyboardStep));
    }
  };

  return (
    <div ref={container} className="flex min-h-0 min-w-0 flex-1">
      <div className="flex min-h-0 shrink-0 flex-col" style={{ width }}>
        {left}
      </div>
      <div
        role="separator"
        aria-orientation="vertical"
        aria-valuenow={width}
        aria-label="Resize panes"
        tabIndex={0}
        className="relative w-px shrink-0 cursor-col-resize bg-border before:absolute before:inset-y-0 before:-right-1 before:-left-1 before:content-[''] hover:bg-accent"
        onPointerDown={startDrag}
        onKeyDown={onKeyDown}
      />
      <div className="flex min-h-0 min-w-0 flex-1 flex-col">{right}</div>
    </div>
  );
}
