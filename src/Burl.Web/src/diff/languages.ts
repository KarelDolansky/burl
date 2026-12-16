/** The parts of Monaco's ILanguageExtensionPoint that language detection reads. */
export interface LanguageInfo {
  id: string;
  extensions?: string[] | undefined;
  filenames?: string[] | undefined;
}

/**
 * Monaco language id for a repository path: exact file name first (`Dockerfile`), then the longest matching
 * extension (`.d.ts` before `.ts`), case-insensitive; `plaintext` otherwise.
 */
export function languageForPath(path: string, languages: readonly LanguageInfo[]): string {
  const name = (path.split('/').pop() ?? path).toLowerCase();
  for (const language of languages) {
    if (language.filenames?.some((filename) => filename.toLowerCase() === name) === true) {
      return language.id;
    }
  }

  let best: { id: string; length: number } | null = null;
  for (const language of languages) {
    for (const extension of language.extensions ?? []) {
      const lower = extension.toLowerCase();
      if (
        name.endsWith(lower) &&
        name.length > lower.length &&
        (best === null || lower.length > best.length)
      ) {
        best = { id: language.id, length: lower.length };
      }
    }
  }
  return best?.id ?? 'plaintext';
}
