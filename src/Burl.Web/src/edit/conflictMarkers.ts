import { splitLines } from '../diff/unified';
import { groupBy } from '../ui/groupBy';

export type ConflictSideName = 'head' | 'incoming';

/** The whole text of each version of the file. */
export type ConflictTexts = Record<ConflictSideName, string>;

/** A half-open interval `[start, end)` of 1-based lines. */
export interface LineRange {
  start: number;
  end: number;
}

/** One conflict that git left in a file between its markers. */
export interface Conflict {
  /** The whole block, markers included. */
  block: LineRange;
  /** The lines of each side between the markers. */
  head: LineRange;
  incoming: LineRange;
  /** What git wrote after the markers: `HEAD`, and the merged branch or the applied commit. */
  headLabel: string;
  incomingLabel: string;
  /** False when lines of the versions look like markers and nothing tells which ones git wrote. */
  certain: boolean;
}

type MarkerCharacter = '<' | '|' | '=' | '>';

/** A line that has the form of a conflict marker. */
interface MarkerLine {
  line: number;
  character: MarkerCharacter;
  size: number;
  text: string;
}

/** The markers of one conflict; git writes the ancestor's only with `merge.conflictStyle` diff3 and zdiff3. */
interface Markers {
  start: MarkerLine;
  ancestor: MarkerLine | null;
  separator: MarkerLine;
  end: MarkerLine;
}

const markerForm = /^(?:([<|>])\1{6,}(?= |$)|={7,}$)/;
const markerForms = /^(?:([<|>])\1{6,}(?= |$).*|={7,}$)/gm;

function markerLine(text: string, line: number): MarkerLine | null {
  const marker = markerForm.exec(text)?.[0];
  return marker === undefined
    ? null
    : { line, character: marker.charAt(0) as MarkerCharacter, size: marker.length, text };
}

/** Stands for the line before the first one and after the last one; text files have no such character. */
const outside = '\0';

const joined = (lines: readonly string[]) => `\n${lines.join('\n')}\n`;

/** The versions that git merged, to tell their lines from the ones git wrote. */
export class ConflictVersions {
  readonly texts: ConflictTexts;
  /** The same texts without differences in line breaks, between two lines that stand for their ends. */
  private readonly lines: ConflictTexts;
  private readonly markerLines: ReadonlySet<string>;

  constructor(texts: ConflictTexts) {
    const whole = (text: string) => joined([outside, ...splitLines(text), outside]);
    this.texts = texts;
    this.lines = { head: whole(texts.head), incoming: whole(texts.incoming) };
    this.markerLines = new Set(
      [this.lines.head, this.lines.incoming].flatMap((text) => text.match(markerForms) ?? []),
    );
  }

  /** Whether a version has this line, which looks like a marker. */
  hasMarkerLine({ text }: MarkerLine): boolean {
    return this.markerLines.has(text);
  }

  /** Whether a version has these lines in a row. */
  has(side: ConflictSideName, lines: readonly string[]): boolean {
    return this.lines[side].includes(joined(lines));
  }
}

function conflictOf({ start, ancestor, separator, end }: Markers, certain: boolean): Conflict {
  const label = ({ text, size }: MarkerLine) => text.slice(size).trim();
  return {
    block: { start: start.line, end: end.line + 1 },
    head: { start: start.line + 1, end: (ancestor ?? separator).line },
    incoming: { start: separator.line + 1, end: end.line },
    headLabel: label(start),
    incomingLabel: label(end),
    certain,
  };
}

/** The conflict that the first markers of a list make when nothing else is between them, or null. */
function readFirst([start, next, afterNext, last]: readonly MarkerLine[]): Markers | null {
  const [ancestor, separator, end] =
    next?.character === '|' ? [next, afterNext, last] : [null, next, afterNext];
  return start?.character === '<' && separator?.character === '=' && end?.character === '>'
    ? { start, ancestor, separator, end }
    : null;
}

/** The markers without those of the blocks that a version has as they are, such as an example in a document. */
function withoutBlocksOfVersions(
  markers: readonly MarkerLine[],
  lines: readonly string[],
  versions: ConflictVersions,
): MarkerLine[] {
  const kept: MarkerLine[] = [];
  let index = 0;
  for (let marker = markers[index]; marker !== undefined; marker = markers[index]) {
    const found = readFirst(markers.slice(index, index + 4));
    if (found !== null && versions.hasMarkerLine(found.start) && versions.hasMarkerLine(found.end)) {
      const block = lines.slice(found.start.line - 1, found.end.line);
      if (versions.has('head', block) || versions.has('incoming', block)) {
        index += found.ancestor === null ? 3 : 4;
        continue;
      }
    }
    kept.push(marker);
    index += 1;
  }
  return kept;
}

/**
 * Every way to read a conflict so that each side is what its version has between the lines around the conflict, which
 * both versions have.
 */
function readingsOfVersions(
  start: MarkerLine,
  following: readonly MarkerLine[],
  lines: readonly string[],
  versions: ConflictVersions,
): Markers[] {
  const lineAt = (line: number) => lines[line - 1] ?? outside;
  const before = lineAt(start.line - 1);
  /** The lines between two markers, after the line before the conflict. */
  const side = (first: MarkerLine, last: MarkerLine) => [before, ...lines.slice(first.line, last.line - 1)];
  const separators = following.filter(({ character }) => character === '=');
  const ends = following.filter(({ character }) => character === '>');

  const readings: Markers[] = [];
  for (const headEnd of following.filter(({ character }) => character === '|' || character === '=')) {
    const head = side(start, headEnd);
    if (!versions.has('head', head)) {
      break;
    }
    const ancestor = headEnd.character === '|' ? headEnd : null;
    for (const separator of ancestor === null
      ? [headEnd]
      : separators.filter(({ line }) => line > ancestor.line)) {
      for (const end of ends.filter(({ line }) => line > separator.line)) {
        const incoming = side(separator, end);
        if (!versions.has('incoming', incoming)) {
          break;
        }
        const after = lineAt(end.line + 1);
        if (versions.has('head', [...head, after]) && versions.has('incoming', [...incoming, after])) {
          readings.push({ start, ancestor, separator, end });
        }
      }
    }
  }
  return readings;
}

/** The first way to read a conflict without the versions, or null when it does not have all of its markers. */
function firstReading(start: MarkerLine, following: readonly MarkerLine[]): Markers | null {
  const separator = following.find(({ character }) => character === '=');
  if (separator === undefined) {
    return null;
  }
  const ancestor = following.find(({ character, line }) => character === '|' && line < separator.line);
  const end = following.find(({ character, line }) => character === '>' && line > separator.line);
  return end === undefined ? null : { start, ancestor: ancestor ?? null, separator, end };
}

/**
 * The conflict that starts at a marker, or null when the marker starts none; `following` are the markers after it.
 * After one that starts none although git may have written it, this one can be a line of that conflict.
 */
function conflictStartingAt(
  start: MarkerLine,
  following: readonly MarkerLine[],
  isAfterUnfinished: boolean,
  lines: readonly string[],
  versions: ConflictVersions,
): Conflict | null {
  // git starts every conflict of a file with the same line.
  const isOfVersion = versions.hasMarkerLine(start);
  const next = following.findIndex(
    ({ character, text }) => character === '<' && (isOfVersion || text === start.text),
  );
  const own = next < 0 ? following : following.slice(0, next);
  const first = firstReading(start, own);
  const isPlain =
    first !== null &&
    !isAfterUnfinished &&
    readFirst([start, ...own.slice(0, 3)]) !== null &&
    own.filter(({ character }) => character === '>').length === 1 &&
    ![start, first.ancestor, first.end].some((marker) => marker !== null && versions.hasMarkerLine(marker));
  if (isPlain && !versions.hasMarkerLine(first.separator)) {
    return conflictOf(first, true);
  }

  const near = readingsOfVersions(start, own, lines, versions);
  const [reading, ...others] = near.length > 0 ? near : readingsOfVersions(start, following, lines, versions);
  if (reading !== undefined) {
    return conflictOf(reading, others.length === 0);
  }
  if (first === null) {
    return null;
  }
  // The conflict was edited: neither side is what its version has.
  const aroundSeparator = lines.slice(first.separator.line - 2, first.separator.line + 1);
  return conflictOf(
    first,
    isPlain && !versions.has('head', aroundSeparator) && !versions.has('incoming', aroundSeparator),
  );
}

/**
 * The conflicts of a file as `git merge` writes them, also with the common ancestor between the sides
 * (`merge.conflictStyle` diff3 and zdiff3), which belongs to neither side. The markers of a block are equally long:
 * seven characters, or what the attribute `conflict-marker-size` says. Longer ones inside a block are conflicts of the
 * ancestor itself. A block without all of its markers is plain text: the user is editing it. The versions can have
 * lines that look like markers, such as the underline of a title of seven letters: git's own are those that leave the
 * lines of each version between them.
 */
export function parseConflicts(text: string, versions: ConflictVersions): Conflict[] {
  const lines = splitLines(text);
  const markers = lines.flatMap((content, index) => markerLine(content, index + 1) ?? []);
  if (!markers.some(({ character }) => character === '<')) {
    return [];
  }
  const lists = new Map(
    [...groupBy(markers, ({ size }) => size)].map(([size, list]) => [
      size,
      withoutBlocksOfVersions(list, lines, versions),
    ]),
  );
  const conflicts: Conflict[] = [];
  let isAfterUnfinished = false;
  for (const marker of markers) {
    if (marker.character !== '<' || marker.line < (conflicts.at(-1)?.block.end ?? 0)) {
      continue;
    }
    const list = lists.get(marker.size) ?? [];
    const index = list.indexOf(marker);
    if (index < 0) {
      continue;
    }
    const conflict = conflictStartingAt(marker, list.slice(index + 1), isAfterUnfinished, lines, versions);
    if (conflict !== null) {
      conflicts.push(conflict);
      isAfterUnfinished = false;
    } else if (!versions.hasMarkerLine(marker)) {
      isAfterUnfinished = true;
    }
  }
  return conflicts;
}
