/** The URL of the settings of git for all repositories, or as they hold in one of them. */
export function gitSettingsPath(repoId: string | null): string {
  return repoId === null
    ? '/git-settings'
    : `/git-settings?${new URLSearchParams({ repo: repoId }).toString()}`;
}
