/** Joiners inside emoji and words, and the tags of flag emoji, look like what they are for. */
const unreadable = /(?!\u200c|\u200d|[\u{e0020}-\u{e007f}])[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]/gu;

/**
 * A name (path, branch, author) as it is: characters that cannot be seen or that change the order of the others are
 * written out like in the editor (`[U+202E]`), so a name cannot look like another one with their help.
 */
export function visibleText(name: string): string {
  return name.replace(
    unreadable,
    (character) => `[U+${(character.codePointAt(0) ?? 0).toString(16).toUpperCase().padStart(4, '0')}]`,
  );
}
