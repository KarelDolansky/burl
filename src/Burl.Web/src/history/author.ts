const graphemes = new Intl.Segmenter(undefined, { granularity: 'grapheme' });

function firstCharacter(word: string): string {
  const [first] = graphemes.segment(word);
  return first?.segment.toLocaleUpperCase() ?? '';
}

/** The first characters of the first and the last word of a name: `Alice Example` is `AE`, `alice` is `A`. */
export function initials(name: string): string {
  const words = name.split(/[^\p{L}\p{M}\p{N}]+/u).filter((word) => word !== '');
  const first = words[0];
  const last = words.at(-1);
  if (first === undefined || last === undefined) {
    return '?';
  }
  return words.length === 1 ? firstCharacter(first) : firstCharacter(first) + firstCharacter(last);
}

/** Lanes 6 and 7 are left out: brown and grey look too much like the others in a small badge. */
const authorLanes = 6;

/** The lane colour of an author: the same for every commit with this e-mail or name, however it is capitalised. */
export function authorLane(id: string): number {
  let hash = 0x811c9dc5;
  for (const byte of new TextEncoder().encode(id.trim().toLowerCase())) {
    hash = Math.imul(hash ^ byte, 0x01000193) >>> 0;
  }
  return hash % authorLanes;
}
