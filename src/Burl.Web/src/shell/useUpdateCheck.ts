import {
  useIsMutating,
  useMutation,
  useMutationState,
  useQueryClient,
  type Mutation,
} from '@tanstack/react-query';
import { queryKeys } from '../api/queryKeys';
import { checkForUpdates } from '../api/updates';

const mutationKey = ['check-for-updates'] as const;

/** Looks for a newer release now. `UpdateBanner` shows the answer, wherever the check was started. */
export function useCheckForUpdates() {
  const queryClient = useQueryClient();
  const { mutate } = useMutation({
    mutationKey,
    mutationFn: checkForUpdates,
    // The answer stays until the user closes it.
    gcTime: Infinity,
    onSuccess: (status) => {
      queryClient.setQueryData(queryKeys.update, status);
    },
  });
  const isChecking = useIsMutating({ mutationKey }) > 0;
  return {
    check: () => {
      if (!isChecking) {
        mutate();
      }
    },
    isChecking,
  };
}

export interface UpdateCheck {
  /** Tells the checks apart. */
  id: number;
  isPending: boolean;
  /** Why the host could not be asked; what went wrong with the check itself is in the update status. */
  error: Error | null;
}

const describe = ({ mutationId, state }: Mutation): UpdateCheck => ({
  id: mutationId,
  isPending: state.status === 'pending',
  error: state.error,
});

/** The last check the user asked for, until its answer is closed. */
export function useLastUpdateCheck(): { check: UpdateCheck | null; close: () => void } {
  const checks = useQueryClient().getMutationCache();
  return {
    check: useMutationState({ filters: { mutationKey }, select: describe }).at(-1) ?? null,
    close: () => {
      for (const answered of checks.findAll({ mutationKey })) {
        checks.remove(answered);
      }
    },
  };
}
