import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useEffect, useState } from 'react';
import { subscribeAppEvent } from '../api/appInfo';
import { queryKeys } from '../api/queryKeys';
import { fetchUpdateStatus, restartToUpdate } from '../api/updates';
import { UnsavedChangesDialog } from '../edit/UnsavedChangesDialog';
import { useEditBuffers } from '../edit/useEditBuffers';
import { useUnsavedFiles } from '../edit/useUnsavedFiles';
import { useLastUpdateCheck } from './useUpdateCheck';

const buttonClass = 'shrink-0 rounded-ui border border-border bg-bg px-2 text-small hover:bg-hover';

/**
 * Offers a newer release and shows the answer of a check the user asked for. Nothing is installed until the user
 * restarts; unsaved edits are asked about first. "Later" hides the offer of that version until the next such check.
 */
export function UpdateBanner() {
  const queryClient = useQueryClient();
  const status = useQuery({ queryKey: queryKeys.update, queryFn: fetchUpdateStatus });
  const buffers = useEditBuffers();
  const unsavedFiles = useUnsavedFiles();
  const { check, close } = useLastUpdateCheck();
  const [dismissed, setDismissed] = useState<string | null>(null);
  const [asking, setAsking] = useState(false);
  const [failure, setFailure] = useState<{ message: string; offer: string } | null>(null);

  useEffect(
    () =>
      subscribeAppEvent('update-changed', () => {
        void queryClient.invalidateQueries({ queryKey: queryKeys.update });
      }),
    [queryClient],
  );

  const update = status.data;
  const version = update?.availableVersion ?? null;
  const offer = `${version ?? ''}/${String(check?.id)}`;
  const isUpdating = update?.phase === 'Downloading' || update?.phase === 'Restarting';
  if (
    update === undefined ||
    (!isUpdating && check === null && (version === null || dismissed === version))
  ) {
    return null;
  }

  const restart = () => {
    setAsking(false);
    setFailure(null);
    restartToUpdate().catch((error: unknown) => {
      setFailure({ message: error instanceof Error ? error.message : String(error), offer });
    });
  };

  const dismiss = () => {
    setDismissed(version);
    close();
  };

  const isChecking = check?.isPending === true;
  const error =
    (failure?.offer === offer ? failure.message : undefined) ?? check?.error?.message ?? update.error;
  const newVersion = `version ${version ?? ''}`;
  return (
    <>
      <div
        role="status"
        aria-label="Update"
        className={`flex items-center gap-2 border-b border-border px-pad py-1 text-small ${
          error === null || isChecking || update.phase !== 'Idle' ? 'bg-panel-2' : 'bg-del-bg'
        }`}
      >
        {update.phase === 'Downloading' ? (
          <>
            <span className="min-w-0 flex-1">
              Downloading {newVersion}… {update.downloadProgress ?? 0}%
            </span>
            <progress
              className="h-1.5 w-32 accent-accent"
              max={100}
              value={update.downloadProgress ?? 0}
              aria-label={`Downloading ${newVersion}`}
            />
          </>
        ) : update.phase === 'Restarting' ? (
          <span className="min-w-0 flex-1">Restarting to update to {newVersion}…</span>
        ) : isChecking ? (
          <span className="min-w-0 flex-1">Checking for updates…</span>
        ) : version === null ? (
          <>
            <span className="min-w-0 flex-1">
              {error ??
                (update.supported
                  ? `Burl ${update.currentVersion ?? ''} is the newest version.`
                  : 'This build of Burl does not update itself.')}
            </span>
            <button type="button" className={buttonClass} onClick={dismiss}>
              Close
            </button>
          </>
        ) : (
          <>
            <span className="min-w-0 flex-1">
              Version {version} is available.{error !== null && ` ${error}`}
            </span>
            <button
              type="button"
              className={buttonClass}
              onClick={() => {
                buffers.afterSaves(() => {
                  if (buffers.hasUnsavedChanges()) {
                    setAsking(true);
                  } else {
                    restart();
                  }
                });
              }}
            >
              Restart to update
            </button>
            <button type="button" className={buttonClass} onClick={dismiss}>
              Later
            </button>
          </>
        )}
      </div>
      {asking && (
        <UnsavedChangesDialog
          files={unsavedFiles()}
          action="Restart to update"
          onProceed={restart}
          onCancel={() => {
            setAsking(false);
          }}
        />
      )}
    </>
  );
}
