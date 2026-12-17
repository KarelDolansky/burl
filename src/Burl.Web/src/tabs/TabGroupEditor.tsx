import { useEffect, useLayoutEffect, useRef, useState, type KeyboardEvent } from 'react';
import { groupColor, groupColorNames, type TabGroup } from './tabGroups';
import { useTabSession } from './useTabSession';

const margin = 4;

/** Names and colours a tab group, below its label. Enter, Escape or a click outside closes it. */
export function TabGroupEditor({
  group,
  x,
  y,
  onClose,
}: {
  group: TabGroup;
  x: number;
  y: number;
  onClose: () => void;
}) {
  const session = useTabSession();
  const panel = useRef<HTMLDivElement>(null);
  const [left, setLeft] = useState(x);

  useLayoutEffect(() => {
    const element = panel.current;
    if (element !== null) {
      setLeft(
        Math.max(margin, Math.min(x, window.innerWidth - element.getBoundingClientRect().width - margin)),
      );
      element.querySelector('input')?.focus();
    }
  }, [x]);

  useEffect(() => {
    const onPointerDown = (event: PointerEvent) => {
      if (!(event.target instanceof Node) || panel.current?.contains(event.target) !== true) {
        onClose();
      }
    };
    window.addEventListener('pointerdown', onPointerDown, true);
    window.addEventListener('blur', onClose);
    return () => {
      window.removeEventListener('pointerdown', onPointerDown, true);
      window.removeEventListener('blur', onClose);
    };
  }, [onClose]);

  const onKeyDown = (event: KeyboardEvent) => {
    if (event.key === 'Escape' || (event.key === 'Enter' && event.target instanceof HTMLInputElement)) {
      event.preventDefault();
      onClose();
    }
  };

  return (
    <div
      ref={panel}
      role="dialog"
      aria-label="Tab group"
      style={{ left, top: y }}
      className="fixed z-50 flex w-60 flex-col gap-2 rounded-ui border border-border bg-panel p-2 shadow-lg"
      onKeyDown={onKeyDown}
    >
      <label className="flex flex-col gap-1 text-small text-muted">
        Name
        <input
          className="h-7 rounded-ui border border-border bg-bg px-2 text-ui text-text"
          value={group.name}
          maxLength={100}
          spellCheck={false}
          autoComplete="off"
          onChange={(event) => {
            session.updateGroup(group.id, { name: event.target.value });
          }}
        />
      </label>
      <div role="radiogroup" aria-label="Colour" className="flex gap-1">
        {groupColorNames.map((name, color) => (
          <button
            key={name}
            type="button"
            role="radio"
            aria-checked={group.color === color}
            aria-label={name}
            title={name}
            className="flex size-6 items-center justify-center rounded-full border-2 border-transparent aria-checked:border-text"
            onClick={() => {
              session.updateGroup(group.id, { color });
            }}
          >
            <span className="size-4 rounded-full" style={{ background: groupColor(color) }} />
          </button>
        ))}
      </div>
    </div>
  );
}
