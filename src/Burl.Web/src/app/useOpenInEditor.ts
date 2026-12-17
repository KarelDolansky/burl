import { useMutation } from '@tanstack/react-query';
import { openInEditor } from '../api/editor';

interface Target {
  path: string;
  line: number;
}

/** Opens working-tree files of a repository in the external editor; keeps the last failure until dismissed. */
export function useOpenInEditor(repoId: string) {
  const mutation = useMutation({
    mutationFn: ({ path, line }: Target) => openInEditor(repoId, path, line),
  });
  return {
    open: (path: string, line: number) => {
      mutation.mutate({ path, line });
    },
    failure: mutation.error === null ? null : { path: mutation.variables.path, error: mutation.error },
    dismiss: mutation.reset,
  };
}
