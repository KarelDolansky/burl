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
  const fixedPane = useRef<HTMLDivElement>(null);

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
    if (event.button === 0) {
      event.currentTarget.focus({ preventScroll: true });
      event.currentTarget.setPointerCapture(event.pointerId);
    }
  };

  const drag = (event: PointerEvent<HTMLDivElement>) => {
    const bounds = container.current?.getBoundingClientRect();
    if (bounds !== undefined && event.currentTarget.hasPointerCapture(event.pointerId)) {
      commit(fixed === 'left' ? event.clientX - bounds.left : bounds.right - event.clientX);
    }
  };

  const onKeyDown = (event: KeyboardEvent) => {
    if (event.key === 'ArrowLeft' || event.key === 'ArrowRight') {
      event.preventDefault();
      const step = (event.key === 'ArrowLeft' ? -keyboardStep : keyboardStep) * (fixed === 'left' ? 1 : -1);
      commit((fixedPane.current?.getBoundingClientRect().width ?? width) + step);
    }
  };

  // The width is kept for a larger window; a smaller one still shows both panes and the divider.
  const fixedStyle = { width, maxWidth: `calc(100% - ${String(minWidth)}px)` };

  return (
    <div ref={container} className="flex min-h-0 min-w-0 flex-1">
      <div
        ref={fixed === 'left' ? fixedPane : undefined}
        className={`flex min-h-0 flex-col ${fixed === 'left' ? 'shrink-0' : 'min-w-0 flex-1'}`}
        style={fixed === 'left' ? fixedStyle : undefined}
      >
        {left}
      </div>
      <div
        role="separator"
        aria-orientation="vertical"
        aria-valuenow={width}
        aria-label="Resize panes"
        tabIndex={0}
        className="relative z-10 w-0 shrink-0 cursor-col-resize border-l border-border before:absolute before:inset-y-0 before:-right-1 before:-left-1.25 before:content-[''] hover:border-accent"
        onPointerDown={startDrag}
        onMouseDown={(event) => {
          // WebKit would select the text that the pointer passes.
          event.preventDefault();
        }}
        onPointerMove={drag}
        onKeyDown={onKeyDown}
      />
      <div
        ref={fixed === 'right' ? fixedPane : undefined}
        className={`flex min-h-0 flex-col ${fixed === 'right' ? 'shrink-0' : 'min-w-0 flex-1'}`}
        style={fixed === 'right' ? fixedStyle : undefined}
      >
        {right}
      </div>
    </div>
  );
}
