/** What follows the loaded commits: nothing, a page to load, one being loaded or one that could not be loaded. */
export type MorePages = 'none' | 'available' | 'loading' | 'failed';

export function morePages(pages: {
  isLoading: boolean;
  hasNextPage: boolean;
  isFetchingNextPage: boolean;
  isFetchNextPageError: boolean;
}): MorePages {
  if (pages.isLoading || pages.isFetchingNextPage) {
    return 'loading';
  }
  if (!pages.hasNextPage) {
    return 'none';
  }
  return pages.isFetchNextPageError ? 'failed' : 'available';
}
