import { queryOptions } from '@tanstack/react-query';
import { fetchGitSettings } from '../api/gitSettings';
import { queryKeys } from '../api/queryKeys';

/** The settings of git in a repository, or for all repositories. */
export const gitSettingsQuery = (repoId: string | null) =>
  queryOptions({
    queryKey: queryKeys.gitSettings(repoId),
    queryFn: ({ signal }) => fetchGitSettings(repoId, signal),
  });
