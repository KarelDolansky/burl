import { useQuery } from '@tanstack/react-query';
import { useEffect, useState, useSyncExternalStore } from 'react';
import { closeWindow, reportUnsavedChanges, subscribeAppEvent } from '../api/appInfo';
import { queryKeys } from '../api/queryKeys';
import { listRepositories } from '../api/repositories';
import { repositoryName } from '../app/paths';
import { ErrorMessage } from '../ui/ErrorMessage';
import { UnsavedChangesDialog } from './UnsavedChangesDialog';
import { useEditBuffers } from './useEditBuffers';

/**
 * Asks about unsaved edits before Burl closes (4.9 Unsaved changes on exit). The window reports them to the host,
 * which then sends `close-requested` instead of closing; a browser tab asks through the browser's own prompt.
 */
export function QuitGuard() {
  const buffers = useEditBuffers();
  const unsaved = useSyncExternalStore(buffers.subscribe, () => buffers.hasUnsavedChanges());
  const repositories = useQuery({ queryKey: queryKeys.repositories, queryFn: listRepositories });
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
        if (buffers.hasUnsavedChanges()) {
          setAsking(true);
        } else {
          closeWindow().catch((error: unknown) => {
            setFailure(error instanceof Error ? error : new Error(String(error)));
          });
        }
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

  const names = new Map(
    (repositories.data ?? []).map((repository) => [
      repository.id,
      repositoryName(repository.workingTree ?? repository.gitDirectory),
    ]),
  );
  const files = buffers.dirtyFiles().map((file) => ({
    ...file,
    label: `${names.get(file.repoId) ?? file.repoId}: ${file.path}`,
  }));

  return (
    <>
      {failure !== null && (
        <div className="border-b border-border p-pad">
          <ErrorMessage error={failure} />
        </div>
      )}
      {asking && (
        <UnsavedChangesDialog
          files={files}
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
