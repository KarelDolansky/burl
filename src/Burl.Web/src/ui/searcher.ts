export type Searcher = (...texts: readonly (string | null)[]) => boolean;

/** Whether something has every word of a search in one of its texts; an empty search finds everything. */
export function searcher(search: string): Searcher {
  const words = search.toLowerCase().split(/\s+/);
  return (...texts) => {
    const all = texts.join('\n').toLowerCase();
    return words.every((word) => all.includes(word));
  };
}
