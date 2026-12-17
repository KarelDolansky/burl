import { useQuery } from '@tanstack/react-query';
import { queryKeys } from '../api/queryKeys';
import { listRepositories } from '../api/repositories';
import { repositoryName } from '../app/paths';
import type { UnsavedFile } from './UnsavedChangesDialog';
import { useEditBuffers } from './useEditBuffers';

/** Every file with unsaved changes, labelled with its repository's name for the unsaved-changes dialog. */
export function useUnsavedFiles(): () => UnsavedFile[] {
  const buffers = useEditBuffers();
  const repositories = useQuery({ queryKey: queryKeys.repositories, queryFn: listRepositories });

  return () => {
    const names = new Map(
      (repositories.data ?? []).map((repository) => [
        repository.id,
        repositoryName(repository.workingTree ?? repository.gitDirectory),
      ]),
    );
    return buffers.dirtyFiles().map((file) => ({
      ...file,
      label: `${names.get(file.repoId) ?? file.repoId}: ${file.path}`,
    }));
  };
}
