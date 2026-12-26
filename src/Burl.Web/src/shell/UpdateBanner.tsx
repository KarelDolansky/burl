import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useEffect, useState } from 'react';
import { subscribeAppEvent } from '../api/appInfo';
import { queryKeys } from '../api/queryKeys';
import { fetchUpdateStatus, restartToUpdate } from '../api/updates';
import { UnsavedChangesDialog } from '../edit/UnsavedChangesDialog';
import { useEditBuffers } from '../edit/useEditBuffers';
import { useUnsavedFiles } from '../edit/useUnsavedFiles';

const buttonClass = 'shrink-0 rounded-ui border border-border bg-bg px-2 text-small hover:bg-hover';

/**
 * Offers a newer release found by the host's background check. Nothing is installed until the
 * user restarts; unsaved edits are asked about first. "Later" hides the offer of that version for this session.
 */
export function UpdateBanner() {
  const queryClient = useQueryClient();
  const status = useQuery({ queryKey: queryKeys.update, queryFn: fetchUpdateStatus });
  const buffers = useEditBuffers();
  const unsavedFiles = useUnsavedFiles();
  const [dismissed, setDismissed] = useState<string | null>(null);
  const [asking, setAsking] = useState(false);
  const [failure, setFailure] = useState<Error | null>(null);

  useEffect(
    () =>
      subscribeAppEvent('update-changed', () => {
        void queryClient.invalidateQueries({ queryKey: queryKeys.update });
      }),
    [queryClient],
  );

  const update = status.data;
  const version = update?.availableVersion ?? null;
  if (update === undefined || version === null || (dismissed === version && update.phase === 'Idle')) {
    return null;
  }

  const restart = () => {
    setAsking(false);
    setFailure(null);
    restartToUpdate().catch((error: unknown) => {
      setFailure(error instanceof Error ? error : new Error(String(error)));
    });
  };

  const error = failure?.message ?? update.error;
  return (
    <>
      <div
        role="status"
        aria-label="Update"
        className={`flex items-center gap-2 border-b border-border px-pad py-1 text-small ${
          error === null || update.phase !== 'Idle' ? 'bg-panel-2' : 'bg-del-bg'
        }`}
      >
        {update.phase === 'Downloading' ? (
          <>
            <span className="min-w-0 flex-1">
              Downloading version {version}… {update.downloadProgress ?? 0}%
            </span>
            <progress
              className="h-1.5 w-32 accent-accent"
              max={100}
              value={update.downloadProgress ?? 0}
              aria-label={`Downloading version ${version}`}
            />
          </>
        ) : update.phase === 'Restarting' ? (
          <span className="min-w-0 flex-1">Restarting to update to version {version}…</span>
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
            <button
              type="button"
              className={buttonClass}
              onClick={() => {
                setDismissed(version);
              }}
            >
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
