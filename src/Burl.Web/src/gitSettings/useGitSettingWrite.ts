import { useMutation, useQueryClient } from '@tanstack/react-query';
import {
  changeGitSettings,
  undoGitSettings,
  type SettingChange,
  type SettingsChanged,
} from '../api/gitSettings';
import { ApiError } from '../api/problem';
import { queryKeys } from '../api/queryKeys';
import { refreshRepository } from '../api/refreshRepository';

/** Names these writes for `useIsMutating`. */
export const gitSettingWriteKey = ['git-setting-write'] as const;

export type GitSettingWrite = { changes: SettingChange[] } | { undo: string };

/**
 * Changes the settings of git, for one repository or for all, and takes a change back. The settings are read again
 * before it ends and before `onWritten` is called, so what is shown then is what git reads. All other data of the
 * repositories that the change holds for is read again after that.
 */
export function useGitSettingWrite(
  repoId: string | null,
  onWritten?: (write: GitSettingWrite, changed: SettingsChanged | null) => void,
) {
  const queryClient = useQueryClient();
  const write = useMutation({
    mutationKey: gitSettingWriteKey,
    mutationFn: async (requested: GitSettingWrite) => {
      if ('changes' in requested) {
        return await changeGitSettings(repoId, requested.changes);
      }
      await undoGitSettings(repoId, requested.undo);
      return null;
    },
    onSettled: async (changed, error, requested) => {
      const settings = queryKeys.gitSettings(repoId);
      await queryClient.invalidateQueries({ queryKey: settings });
      if (error === null) {
        onWritten?.(requested, changed ?? null);
      }
      if (repoId === null) {
        void queryClient.invalidateQueries({ queryKey: ['repo'] });
      } else {
        void refreshRepository(queryClient, repoId, { isStale: (key) => key[2] !== settings[2] });
      }
    },
  });
  const isTrustRefusal = write.error instanceof ApiError && write.error.kind === 'writes-not-allowed';

  return {
    ...write,
    error: isTrustRefusal ? null : write.error,
    /** What the repository defines, when the user has to trust it before Burl changes it. */
    trustRequest:
      isTrustRefusal && write.error instanceof ApiError
        ? [
            ...(write.error.problem?.commandSettings ?? []),
            ...(write.error.problem?.writeCommandSettings ?? []),
          ]
        : null,
  };
}
