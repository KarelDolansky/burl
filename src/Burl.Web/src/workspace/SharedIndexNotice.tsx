import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { queryKeys } from '../api/queryKeys';
import {
  declineMinimalCheck,
  fetchSharedIndex,
  setMinimalCheck,
  type SharedIndexInfo,
} from '../api/sharedIndex';
import { useWriteRunner } from '../app/useWriteRunner';
import { WriteTrustDialog } from '../changes/WriteTrustDialog';
import { ErrorMessage } from '../ui/ErrorMessage';

/**
 * Offers `core.checkStat=minimal` in a repository that git on Windows and git in WSL both use: each records other data
 * of the same files, so after one of them the other reads every file again.
 */
export function SharedIndexNotice({ repoId }: { repoId: string }) {
  const queryClient = useQueryClient();
  const queryKey = queryKeys.sharedIndex(repoId);
  const sharedIndex = useQuery({ queryKey, queryFn: ({ signal }) => fetchSharedIndex(repoId, signal) });
  const runner = useWriteRunner<'minimal-check'>(repoId, 'shared-index');
  const decline = useMutation({
    mutationFn: () => declineMinimalCheck(repoId),
    onSuccess: async () => {
      await queryClient.cancelQueries({ queryKey });
      queryClient.setQueryData<SharedIndexInfo>(queryKey, { offersMinimalCheck: false });
    },
  });

  if (sharedIndex.data?.offersMinimalCheck !== true) {
    return null;
  }

  const pending = runner.pending || decline.isPending;
  const error = runner.failure?.error ?? decline.error;
  return (
    <section
      aria-label="Repository shared with another system"
      className="flex shrink-0 flex-col gap-1 border-b border-border bg-panel-2 px-pad py-1 text-small"
    >
      <div className="flex items-start gap-2">
        <div className="min-w-0 flex-1">
          <p>
            Git on Windows and git in WSL or another Linux both use this repository. They record different
            data about the same files, so after one of them the other reads every file again.
          </p>
          <p className="text-muted">
            With <code className="font-mono">core.checkStat = minimal</code> in this repository&apos;s
            configuration, both compare only the size and the modification time.
          </p>
        </div>
        <button
          type="button"
          className="shrink-0 rounded-ui border border-accent bg-accent px-2 text-accent-text disabled:opacity-60"
          disabled={pending}
          onClick={() => {
            runner.perform('minimal-check', () => setMinimalCheck(repoId));
          }}
        >
          Set it
        </button>
        <button
          type="button"
          className="shrink-0 rounded-ui border border-border bg-bg px-2 hover:bg-hover disabled:opacity-60"
          disabled={pending}
          onClick={() => {
            decline.mutate();
          }}
        >
          Not here
        </button>
      </div>
      {error !== null && <ErrorMessage error={error} />}
      {runner.trustRequest !== null && (
        <WriteTrustDialog
          repoId={repoId}
          settings={runner.trustRequest.settings}
          onCancel={runner.dismissTrustRequest}
          onTrusted={() => {
            const { retry } = runner.trustRequest ?? { retry: () => undefined };
            runner.dismissTrustRequest();
            retry();
          }}
        />
      )}
    </section>
  );
}
