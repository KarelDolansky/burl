import { useMutation, useQuery } from '@tanstack/react-query';
import { fetchGitHubRepository, openWebPage } from '../api/github';
import { queryKeys } from '../api/queryKeys';
import type { MenuAction } from '../ui/ContextMenu';
import { commitUrl, fileUrl, issueUrl } from './links';

/**
 * The GitHub repository of a local repository and links to its pages, opened in the default browser. Without a remote
 * on github.com the actions are empty. Keeps the last failure to open a page until it is dismissed.
 */
export function useGitHub(repoId: string) {
  const query = useQuery({
    queryKey: queryKeys.gitHub(repoId),
    queryFn: () => fetchGitHubRepository(repoId),
    staleTime: Number.POSITIVE_INFINITY,
  });
  const open = useMutation({ mutationFn: openWebPage });
  const repository = query.data ?? null;
  const visit = (url: string) => {
    open.mutate(url);
  };

  return {
    repository,
    /** Opens a page on github.com, such as the run of a check. */
    openPage: visit,
    openCommit:
      repository === null
        ? null
        : (commit: string) => {
            visit(commitUrl(repository, commit));
          },
    openIssue:
      repository === null
        ? null
        : (issue: number) => {
            visit(issueUrl(repository, issue));
          },
    /** "Open on GitHub" for a file at a commit, at a line when one is given; none without a GitHub repository. */
    fileActions: (commit: string, path: string, line?: number): MenuAction[] =>
      repository === null
        ? []
        : [
            {
              label: line === undefined ? 'Open on GitHub' : 'Open line on GitHub',
              onSelect: () => {
                visit(fileUrl(repository, commit, path, line));
              },
            },
          ],
    failure: open.error,
    dismiss: open.reset,
  };
}
