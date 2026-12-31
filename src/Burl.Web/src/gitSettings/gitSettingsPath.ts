/** The URL of the settings of git for all repositories, or as they hold in one of them; `search` is in the search field. */
export function gitSettingsPath(repoId: string | null, search = ''): string {
  const query = new URLSearchParams({
    ...(repoId === null ? {} : { repo: repoId }),
    ...(search === '' ? {} : { search }),
  }).toString();
  return query === '' ? '/git-settings' : `/git-settings?${query}`;
}
