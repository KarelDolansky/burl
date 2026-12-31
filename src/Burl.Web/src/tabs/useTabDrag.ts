import {
  useCallback,
  useEffect,
  useRef,
  useState,
  type CSSProperties,
  type MouseEvent,
  type PointerEvent,
  type RefObject,
} from 'react';
import type { StripItem } from './tabGroups';
import { dropAt, groupOf, partKey, partsOf, partsOfMovable, type Box, type Movable } from './tabOrder';

/** How far the pointer moves before a press becomes a drag. */
const threshold = 5;
/** Near an edge of a strip that does not fit, a drag scrolls it. */
const scrollZone = 32;
const scrollStep = 8;

interface Press {
  movable: Movable;
  pointerId: number;
  startX: number;
}

interface Drag {
  movable: Movable;
  /** The strip and its parts as they were when the drag began. */
  strip: readonly StripItem[];
  signature: string;
  boxes: ReadonlyMap<string, Box>;
  gap: number;
  /** How far the pointer is from where it was pressed, scrolling included. */
  distance: number;
  /** The pointer is released, and the strip is about to change. */
  dropped: boolean;
}

interface Layout {
  strip: StripItem[];
  offsets: ReadonlyMap<string, number>;
  groupId: string | undefined;
}

export interface TabDrag {
  listProps: {
    onPointerDownCapture: () => void;
    onPointerMove: (event: PointerEvent) => void;
    onPointerUp: (event: PointerEvent) => void;
    onLostPointerCapture: () => void;
    onClickCapture: (event: MouseEvent) => void;
  };
  /** For the element of a tab or label. */
  partProps: (movable: Movable) => {
    'data-part': string;
    'data-dragged': true | undefined;
    style: CSSProperties | undefined;
    onPointerDown: (event: PointerEvent) => void;
  };
  /** The group that a tab would be in if it was dropped now; for other tabs the group that they are in. */
  groupIdOf: (repoId: string) => string | undefined;
}

/**
 * Lets the user drag tabs and groups along the strip, as in a browser: the others make room, and Escape puts everything back.
 * @param list The element that is dragged on.
 * @param strip The tabs and groups as they are.
 * @param onDrop Called with the strip as it is to be.
 */
export function useTabDrag(
  list: RefObject<HTMLUListElement | null>,
  strip: readonly StripItem[],
  onDrop: (strip: StripItem[]) => void,
): TabDrag {
  const press = useRef<Press | null>(null);
  const swallowsClick = useRef(false);
  const [current, setCurrent] = useState<Drag | null>(null);
  const signature = signatureOf(strip);
  const drag = current?.signature === signature ? current : null;
  if (drag !== current) {
    // Another tab was opened or closed, or the dropped one is in its place now.
    setCurrent(null);
  }
  const layout = drag === null ? null : layoutOf(drag);

  const isDragging = drag?.dropped === false;
  useEffect(() => {
    if (!isDragging) {
      return;
    }
    const cancel = () => {
      press.current = null;
      setCurrent(null);
    };
    const onKeyDown = (event: KeyboardEvent) => {
      if (event.key === 'Escape') {
        event.preventDefault();
        event.stopPropagation();
        cancel();
      }
    };
    window.addEventListener('keydown', onKeyDown, true);
    window.addEventListener('blur', cancel);
    return () => {
      window.removeEventListener('keydown', onKeyDown, true);
      window.removeEventListener('blur', cancel);
    };
  }, [isDragging]);

  const pointerX = useRef(0);
  const scrolled = useRef(0);
  const distanceOf = useCallback(
    ({ startX }: Press) => pointerX.current - startX + (list.current?.scrollLeft ?? 0) - scrolled.current,
    [list],
  );
  const follow = useCallback(() => {
    if (press.current !== null) {
      const distance = distanceOf(press.current);
      setCurrent((previous) => (previous === null ? null : { ...previous, distance }));
    }
  }, [distanceOf]);
  useEffect(() => {
    if (!isDragging) {
      return;
    }
    let frame = 0;
    const scroll = () => {
      const element = list.current;
      if (element !== null) {
        const bounds = element.getBoundingClientRect();
        const before = element.scrollLeft;
        if (pointerX.current < bounds.left + scrollZone) {
          element.scrollLeft -= scrollStep;
        } else if (pointerX.current > bounds.right - scrollZone) {
          element.scrollLeft += scrollStep;
        }
        if (element.scrollLeft !== before) {
          follow();
        }
      }
      frame = requestAnimationFrame(scroll);
    };
    frame = requestAnimationFrame(scroll);
    return () => {
      cancelAnimationFrame(frame);
    };
  }, [isDragging, follow, list]);

  return {
    listProps: {
      onPointerDownCapture: () => {
        swallowsClick.current = false;
      },
      onPointerMove: (event) => {
        const pressed = press.current;
        const element = list.current;
        if (pressed?.pointerId !== event.pointerId || element === null) {
          return;
        }
        pointerX.current = event.clientX;
        if (current !== null) {
          follow();
        } else if ((event.buttons & 1) === 0) {
          press.current = null;
        } else if (Math.abs(event.clientX - pressed.startX) >= threshold) {
          element.setPointerCapture(event.pointerId);
          swallowsClick.current = true;
          setCurrent({
            movable: pressed.movable,
            strip,
            signature,
            ...measure(element),
            distance: distanceOf(pressed),
            dropped: false,
          });
        }
      },
      onPointerUp: (event) => {
        const pressed = press.current;
        if (pressed?.pointerId !== event.pointerId) {
          return;
        }
        press.current = null;
        pointerX.current = event.clientX;
        const dropped = drag === null ? null : { ...drag, distance: distanceOf(pressed), dropped: true };
        const result = dropped === null ? null : layoutOf(dropped);
        if (result === null || signatureOf(result.strip) === signature) {
          setCurrent(null);
        } else {
          setCurrent(dropped);
          onDrop(result.strip);
        }
      },
      onLostPointerCapture: () => {
        if (press.current !== null) {
          press.current = null;
          setCurrent(null);
        }
      },
      onClickCapture: (event) => {
        // The click after a drag belongs to it, but one of the keyboard does not.
        if (swallowsClick.current && event.detail !== 0) {
          event.preventDefault();
          event.stopPropagation();
        }
      },
    },
    partProps: (movable) => {
      const key = partKey(movable);
      return {
        'data-part': key,
        'data-dragged':
          drag !== null && partsOfMovable(drag.strip, drag.movable).includes(key) ? true : undefined,
        style: styleOf(key, layout, drag),
        onPointerDown: (event) => {
          if (event.button === 0 && event.pointerType !== 'touch') {
            press.current = { movable, pointerId: event.pointerId, startX: event.clientX };
            pointerX.current = event.clientX;
            scrolled.current = list.current?.scrollLeft ?? 0;
          }
        },
      };
    },
    groupIdOf: (repoId) =>
      drag?.movable.kind === 'tab' && drag.movable.id === repoId ? layout?.groupId : groupOf(strip, repoId),
  };
}

/** What the strip looks like: its tabs and labels in order and the group of each tab. */
function signatureOf(strip: readonly StripItem[]): string {
  return JSON.stringify(
    strip.map((item) =>
      item.kind === 'tab'
        ? item.repository.id
        : [item.group.id, item.group.collapsed, item.repositories.map((repository) => repository.id)],
    ),
  );
}

function measure(list: HTMLUListElement): { boxes: Map<string, Box>; gap: number } {
  const start = list.getBoundingClientRect().left - list.scrollLeft;
  const boxes = new Map<string, Box>();
  for (const element of list.querySelectorAll<HTMLElement>('[data-part]')) {
    const bounds = element.getBoundingClientRect();
    boxes.set(element.dataset.part ?? '', { left: bounds.left - start, width: bounds.width });
  }
  return { boxes, gap: Number.parseFloat(getComputedStyle(list).columnGap) || 0 };
}

/** Where every part is shown while the drag goes on. */
function layoutOf({ movable, strip, boxes, gap, distance, dropped }: Drag): Layout | null {
  const moving = partsOfMovable(strip, movable);
  const movingBoxes = moving.flatMap((part) => boxes.get(part) ?? []);
  const others = partsOf(strip).filter((part) => !moving.includes(part));
  const [first] = movingBoxes;
  const last = movingBoxes.at(-1);
  if (first === undefined || last === undefined) {
    return null;
  }

  const width = last.left + last.width - first.left;
  const compact = new Map<string, Box>();
  for (const part of others) {
    const box = boxes.get(part);
    if (box !== undefined) {
      compact.set(part, { ...box, left: box.left > first.left ? box.left - width - gap : box.left });
    }
  }
  const moved = dropAt(strip, movable, { left: first.left + distance, width }, compact);
  if (moved === null) {
    return null;
  }

  const offsets = new Map<string, number>();
  others.forEach((part, index) => {
    const left = (compact.get(part)?.left ?? 0) + (index >= moved.index ? width + gap : 0);
    offsets.set(part, left - (boxes.get(part)?.left ?? 0));
  });
  const end = Math.max(0, ...[...compact.values()].map((box) => box.left + box.width + gap));
  const behind = others[moved.index];
  const place = behind === undefined ? end : (compact.get(behind)?.left ?? end);
  const left = dropped ? place : Math.max(0, Math.min(first.left + distance, end));
  for (const part of moving) {
    offsets.set(part, left - first.left);
  }
  return {
    strip: moved.strip,
    offsets,
    groupId: movable.kind === 'tab' ? groupOf(moved.strip, movable.id) : undefined,
  };
}

function styleOf(key: string, layout: Layout | null, drag: Drag | null): CSSProperties | undefined {
  if (layout === null || drag === null) {
    return undefined;
  }
  const transform = `translateX(${String(layout.offsets.get(key) ?? 0)}px)`;
  return partsOfMovable(drag.strip, drag.movable).includes(key)
    ? { transform, position: 'relative', zIndex: 1 }
    : { transform, transition: 'transform 120ms ease-out' };
}
