import { useEffect, useState, useSyncExternalStore } from 'react';
import { closeWindow, reportUnsavedChanges, subscribeAppEvent } from '../api/appInfo';
import { ErrorMessage } from '../ui/ErrorMessage';
import { UnsavedChangesDialog } from './UnsavedChangesDialog';
import { useEditBuffers } from './useEditBuffers';
import { useUnsavedFiles } from './useUnsavedFiles';

/**
 * Asks about unsaved edits before Burl closes (4.9 Unsaved changes on exit). The window reports them to the host,
 * which then sends `close-requested` instead of closing; a browser tab asks through the browser's own prompt.
 */
export function QuitGuard() {
  const buffers = useEditBuffers();
  const unsaved = useSyncExternalStore(buffers.subscribe, () => buffers.hasUnsavedChanges());
  const unsavedFiles = useUnsavedFiles();
  const [asking, setAsking] = useState(false);
  const [failure, setFailure] = useState<Error | null>(null);

  useEffect(() => {
    reportUnsavedChanges(unsaved).catch((error: unknown) => {
      setFailure(error instanceof Error ? error : new Error(String(error)));
    });
  }, [unsaved]);

  useEffect(
    () =>
      subscribeAppEvent('close-requested', () => {
        buffers.afterSaves(() => {
          if (buffers.hasUnsavedChanges()) {
            setAsking(true);
          } else {
            closeWindow().catch((error: unknown) => {
              setFailure(error instanceof Error ? error : new Error(String(error)));
            });
          }
        });
      }),
    [buffers],
  );

  useEffect(() => {
    if (!unsaved) {
      return;
    }
    const onBeforeUnload = (event: BeforeUnloadEvent) => {
      event.preventDefault();
    };
    window.addEventListener('beforeunload', onBeforeUnload);
    return () => {
      window.removeEventListener('beforeunload', onBeforeUnload);
    };
  }, [unsaved]);

  const close = () => {
    setAsking(false);
    closeWindow().catch((error: unknown) => {
      setFailure(error instanceof Error ? error : new Error(String(error)));
    });
  };

  return (
    <>
      {failure !== null && (
        <div className="border-b border-border p-pad">
          <ErrorMessage error={failure} />
        </div>
      )}
      {asking && (
        <UnsavedChangesDialog
          files={unsavedFiles()}
          action="Quit Burl"
          onProceed={close}
          onCancel={() => {
            setAsking(false);
          }}
        />
      )}
    </>
  );
}
