import { useMutation, useQuery } from '@tanstack/react-query';
import { openContainingFolder, openInEditor } from '../api/editor';
import { queryKeys } from '../api/queryKeys';
import { listRepositories } from '../api/repositories';
import type { MenuAction } from '../ui/ContextMenu';
import { useRepositoryAccess } from './repositoryAccess';

type ItemAction =
  { kind: 'copy'; text: string } | { kind: 'editor'; path: string } | { kind: 'folder'; path: string };

function perform(repoId: string, action: ItemAction): Promise<void> {
  switch (action.kind) {
    case 'copy':
      return navigator.clipboard.writeText(action.text);
    case 'editor':
      return openInEditor(repoId, action.path, 1);
    case 'folder':
      return openContainingFolder(repoId, action.path);
  }
}

/**
 * Actions on the items of a repository's lists: copy a commit id, name or path, open a working-tree file in the
 * external editor, open the folder that contains it. Keeps the last failure until it is dismissed.
 */
export function useItemActions(repoId: string) {
  const repositories = useQuery({ queryKey: queryKeys.repositories, queryFn: listRepositories });
  const hasWorkingTree = repositories.data?.find((repository) => repository.id === repoId)?.isBare === false;
  const mutation = useMutation({ mutationFn: (action: ItemAction) => perform(repoId, action) });
  const { server } = useRepositoryAccess();
  const noLocalFiles =
    server !== null
      ? { disabled: true, title: `The files are on ${server}.` }
      : hasWorkingTree
        ? {}
        : { disabled: true, title: 'A bare repository has no working tree.' };

  return {
    copy: (text: string) => {
      mutation.mutate({ kind: 'copy', text });
    },
    /** Copy path, open in the external editor and open the containing folder, for a context menu. */
    pathActions: (path: string, isDirectory: boolean): MenuAction[] => [
      {
        label: 'Copy path',
        onSelect: () => {
          mutation.mutate({ kind: 'copy', text: path });
        },
      },
      {
        label: 'Open in external editor',
        ...(isDirectory ? { disabled: true, title: 'Only files open in the editor.' } : noLocalFiles),
        onSelect: () => {
          mutation.mutate({ kind: 'editor', path });
        },
      },
      {
        label: 'Open containing folder',
        ...noLocalFiles,
        onSelect: () => {
          mutation.mutate({ kind: 'folder', path });
        },
      },
    ],
    failure: mutation.error,
    dismiss: mutation.reset,
  };
}
