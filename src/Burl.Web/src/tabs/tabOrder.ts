import type { RepositoryInfo } from '../api/repositories';
import type { StripItem } from './tabGroups';

/** What moves in the strip: a tab, or a group with its tabs. */
export interface Movable {
  kind: 'tab' | 'group';
  id: string;
}

/** Where something is in the strip, in pixels from its start. */
export interface Box {
  left: number;
  width: number;
}

/** A place for a tab in the strip without it: in front of an item, or in the group `item` in front of its tab `tab`. */
interface Place {
  item: number;
  tab: number | null;
}

/** The strip after a move, and where what moved stands there. */
export interface Moved {
  strip: StripItem[];
  /** The number of tabs and labels in front of it. */
  index: number;
}

/** The key of a tab or of the label of a group. */
export function partKey({ kind, id }: Movable): string {
  return `${kind}:${id}`;
}

/** The keys of the tabs and labels that are shown, in order. A collapsed group shows only its label. */
export function partsOf(strip: readonly StripItem[]): string[] {
  return strip.flatMap((item) => {
    if (item.kind === 'tab') {
      return [partKey({ kind: 'tab', id: item.repository.id })];
    }
    const label = partKey({ kind: 'group', id: item.group.id });
    return item.group.collapsed
      ? [label]
      : [label, ...item.repositories.map((repository) => partKey({ kind: 'tab', id: repository.id }))];
  });
}

/** The keys of the parts that move together. */
export function partsOfMovable(strip: readonly StripItem[], movable: Movable): string[] {
  return movable.kind === 'tab'
    ? [partKey(movable)]
    : partsOf(strip.filter((item) => item.kind === 'group' && item.group.id === movable.id));
}

/** The group of a tab in the strip. */
export function groupOf(strip: readonly StripItem[], repoId: string): string | undefined {
  const item = strip.find(
    (candidate) =>
      candidate.kind === 'group' && candidate.repositories.some((repository) => repository.id === repoId),
  );
  return item?.kind === 'group' ? item.group.id : undefined;
}

/** Takes a tab out of the strip. A group stays, also when that was its only tab, because the tab can go back there. */
function take(
  strip: readonly StripItem[],
  repoId: string,
): { rest: StripItem[]; tab: RepositoryInfo } | null {
  const tab = strip
    .flatMap((item) => (item.kind === 'tab' ? [item.repository] : item.repositories))
    .find((repository) => repository.id === repoId);
  if (tab === undefined) {
    return null;
  }
  const rest = strip.flatMap((item): StripItem[] => {
    if (item.kind === 'tab') {
      return item.repository.id === repoId ? [] : [item];
    }
    return [{ ...item, repositories: item.repositories.filter((repository) => repository.id !== repoId) }];
  });
  return { rest, tab };
}

/** Every place for a tab from left to right. The end of a group and the place behind it look the same. */
function placesOf(rest: readonly StripItem[]): Place[] {
  const places: Place[] = [];
  rest.forEach((item, index) => {
    places.push({ item: index, tab: null });
    if (item.kind === 'group' && !item.group.collapsed) {
      for (let tab = 0; tab <= item.repositories.length; tab++) {
        places.push({ item: index, tab });
      }
    }
  });
  places.push({ item: rest.length, tab: null });
  return places;
}

function indexOf(rest: readonly StripItem[], place: Place): number {
  const before = partsOf(rest.slice(0, place.item)).length;
  return place.tab === null ? before : before + 1 + place.tab;
}

function put(rest: readonly StripItem[], tab: RepositoryInfo, place: Place): Moved {
  const index = indexOf(rest, place);
  if (place.tab === null) {
    return {
      strip: withoutEmptyGroups(rest.toSpliced(place.item, 0, { kind: 'tab', repository: tab })),
      index,
    };
  }
  const at = place.tab;
  return {
    strip: withoutEmptyGroups(
      rest.map((item, position) =>
        item.kind === 'group' && position === place.item
          ? { ...item, repositories: item.repositories.toSpliced(at, 0, tab) }
          : item,
      ),
    ),
    index,
  };
}

function withoutEmptyGroups(strip: readonly StripItem[]): StripItem[] {
  return strip.filter((item) => item.kind === 'tab' || item.repositories.length > 0);
}

/** The number of boxes whose middle the left edge of what is dragged has passed. */
function passed(boxes: readonly Box[], left: number): number {
  return boxes.filter((box) => left > box.left + box.width / 2).length;
}

/**
 * Drops what is dragged. A tab that is dropped in an expanded group joins it. At the end of a group its own tab stays in it
 * until it is half its width away, and another tab joins once it covers a quarter of the last one.
 * @param strip The strip before the drag.
 * @param movable What is dragged.
 * @param dragged Where it is dragged to.
 * @param others The boxes of the other parts by key, moved together as if it was gone.
 */
export function dropAt(
  strip: readonly StripItem[],
  movable: Movable,
  dragged: Box,
  others: ReadonlyMap<string, Box>,
): Moved | null {
  const boxesOf = (parts: readonly string[]) => parts.flatMap((part) => others.get(part) ?? []);
  if (movable.kind === 'group') {
    const rest = strip.filter((item) => item.kind === 'tab' || item.group.id !== movable.id);
    const units = rest.map((item) => {
      const boxes = boxesOf(partsOf([item]));
      const left = Math.min(...boxes.map((box) => box.left));
      return { left, width: Math.max(...boxes.map((box) => box.left + box.width)) - left };
    });
    return putGroup(strip, movable.id, passed(units, dragged.left));
  }

  const taken = take(strip, movable.id);
  if (taken === null) {
    return null;
  }
  const { rest, tab } = taken;
  const boxes = boxesOf(partsOf(rest));
  const index = passed(boxes, dragged.left);
  const [first, second] = placesOf(rest).filter((place) => indexOf(rest, place) === index);
  if (first === undefined) {
    return null;
  }
  const last = boxes[index - 1];
  const group = rest[first.item];
  if (second === undefined || last === undefined || group?.kind !== 'group') {
    return put(rest, tab, first);
  }
  const end = last.left + last.width;
  const joins =
    groupOf(strip, movable.id) === group.group.id
      ? dragged.left < end + dragged.width / 2
      : dragged.left < end - last.width / 4;
  return put(rest, tab, joins ? first : second);
}

function putGroup(strip: readonly StripItem[], groupId: string, position: number): Moved | null {
  const group = strip.find((item) => item.kind === 'group' && item.group.id === groupId);
  if (group === undefined || position < 0) {
    return null;
  }
  const rest = strip.filter((item) => item !== group);
  return position > rest.length
    ? null
    : { strip: rest.toSpliced(position, 0, group), index: partsOf(rest.slice(0, position)).length };
}

/**
 * Moves a tab or a group by one place. A tab goes into an expanded group and out of it on its way, without passing another
 * tab then.
 * @returns null at the end of the strip.
 */
export function step(strip: readonly StripItem[], movable: Movable, offset: 1 | -1): Moved | null {
  if (movable.kind === 'group') {
    const position = strip.findIndex((item) => item.kind === 'group' && item.group.id === movable.id);
    return position < 0 ? null : putGroup(strip, movable.id, position + offset);
  }
  const taken = take(strip, movable.id);
  if (taken === null) {
    return null;
  }
  const item = strip.findIndex((candidate) =>
    candidate.kind === 'tab'
      ? candidate.repository.id === movable.id
      : candidate.repositories.some((repository) => repository.id === movable.id),
  );
  const current = strip[item];
  const tab =
    current?.kind === 'group'
      ? current.repositories.findIndex((repository) => repository.id === movable.id)
      : null;
  if (current?.kind === 'group' && current.group.collapsed) {
    return put(taken.rest, taken.tab, { item: offset === 1 ? item + 1 : item, tab: null });
  }
  const places = placesOf(taken.rest);
  const place = places[places.findIndex((other) => other.item === item && other.tab === tab) + offset];
  return place === undefined ? null : put(taken.rest, taken.tab, place);
}

/** Puts a tab at the end of a group. */
export function join(strip: readonly StripItem[], repoId: string, groupId: string): Moved | null {
  const taken = take(strip, repoId);
  const item = taken?.rest.findIndex(
    (candidate) => candidate.kind === 'group' && candidate.group.id === groupId,
  );
  const group = item === undefined ? undefined : taken?.rest[item];
  return taken === null || item === undefined || group?.kind !== 'group'
    ? null
    : put(taken.rest, taken.tab, { item, tab: group.repositories.length });
}
