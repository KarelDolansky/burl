import { useState } from 'react';
import { undoDiscard } from '../api/changes';
import { useRepositoryState } from '../app/useRepositoryState';
import { useWriteRunner } from '../app/useWriteRunner';
import { useCommand } from '../keyboard/useCommand';
import { DiscardedChangesDialog } from './DiscardedChangesDialog';
import { InterruptedDiscardNotice } from './InterruptedDiscardNotice';
import type { LastDiscard } from './useWorkingTreeWrites';
import { WriteTrustDialog } from './WriteTrustDialog';

/** "Restore discarded changes…" of a repository tab, in any view, and the notice about an interrupted discard. */
export function DiscardedChangesCommand({ repoId }: { repoId: string }) {
  const [open, setOpen] = useState(false);
  const runner = useWriteRunner<'restore'>(repoId, 'discarded-changes');
  const [, setLast] = useRepositoryState<LastDiscard | null>(repoId, 'changes.undoable', null);
  useCommand('changes.restoreDiscarded', () => {
    setOpen(true);
  });

  return (
    <>
      <InterruptedDiscardNotice
        repoId={repoId}
        onShow={() => {
          setOpen(true);
        }}
      />
      {open && (
        <DiscardedChangesDialog
          repoId={repoId}
          pending={runner.pending}
          failure={runner.failure?.error ?? null}
          onDismissFailure={runner.dismissFailure}
          onRestore={(backupId) => {
            runner.perform('restore', async () => {
              await undoDiscard(repoId, backupId);
              setLast((last) => (last?.backupId === backupId ? null : last));
            });
          }}
          onClose={() => {
            runner.dismissFailure();
            setOpen(false);
          }}
        />
      )}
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
    </>
  );
}
