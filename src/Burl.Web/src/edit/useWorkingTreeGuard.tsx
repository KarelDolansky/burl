import { useCallback, useState, type ReactNode } from 'react';
import { UnsavedChangesDialog } from './UnsavedChangesDialog';
import { useDirtyPaths, useEditBuffers } from './useEditBuffers';

/**
 * Asks about unsaved edits before an action changes the working tree (switch, pull, stash): `guard` runs the action
 * at once when nothing is unsaved, otherwise after the user saved or dropped the edits. Render `dialog`; `onDone`
 * gets the focus back after it closes.
 */
export function useWorkingTreeGuard(repoId: string, onDone: () => void = () => undefined) {
  const buffers = useEditBuffers();
  const dirtyPaths = useDirtyPaths(repoId);
  const [pending, setPending] = useState<{ action: string; proceed: () => void } | null>(null);
  const guard = useCallback(
    (action: string, proceed: () => void) => {
      buffers.afterSaves(() => {
        if (buffers.dirtyPaths(repoId).size > 0) {
          setPending({ action, proceed });
        } else {
          proceed();
        }
      }, repoId);
    },
    [buffers, repoId],
  );

  const dialog: ReactNode =
    pending === null ? null : (
      <UnsavedChangesDialog
        files={[...dirtyPaths].map((path) => ({ repoId, path, label: path }))}
        action={pending.action}
        onCancel={() => {
          setPending(null);
          onDone();
        }}
        onProceed={() => {
          const { proceed } = pending;
          setPending(null);
          proceed();
          onDone();
        }}
      />
    );

  return { dialog, guard };
}
