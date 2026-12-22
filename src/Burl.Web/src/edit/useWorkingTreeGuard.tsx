import { useCallback, useState, type ReactNode } from 'react';
import { UnsavedChangesDialog } from './UnsavedChangesDialog';
import { useDirtyPaths } from './useEditBuffers';

/**
 * Asks about unsaved edits before an action changes the working tree (switch, pull, stash): `guard` runs the action
 * at once when nothing is unsaved, otherwise after the user saved or dropped the edits. Render `dialog`; `onDone`
 * gets the focus back after it closes.
 */
export function useWorkingTreeGuard(repoId: string, onDone: () => void = () => undefined) {
  const dirtyPaths = useDirtyPaths(repoId);
  const [pending, setPending] = useState<{ action: string; proceed: () => void } | null>(null);
  const guard = useCallback(
    (action: string, proceed: () => void) => {
      if (dirtyPaths.size > 0) {
        setPending({ action, proceed });
      } else {
        proceed();
      }
    },
    [dirtyPaths],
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
