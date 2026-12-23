import { useQuery } from '@tanstack/react-query';
import { useEffect, useRef, useState, type SyntheticEvent } from 'react';
import { queryKeys } from '../api/queryKeys';
import { subscribeProgress, type RemoteProgress } from '../api/remotes';
import { cloneProgressUrl, cloneRepository } from '../api/repositoryCreation';
import { fetchSettings } from '../api/settings';
import { ErrorMessage } from '../ui/ErrorMessage';
import { Modal } from '../ui/Modal';
import { cloneNameOf, joinPath, parentFolderOf } from './cloneTarget';
import { FolderField } from './FolderField';

const buttonClass = 'h-7 rounded-ui border border-border px-3 hover:bg-hover disabled:text-muted';
const submitClass = 'h-7 rounded-ui border border-accent bg-accent px-3 text-accent-text disabled:opacity-50';
const inputClass = 'h-7 rounded-ui border border-border bg-bg px-2 font-mono disabled:text-muted';

/**
 * Clones a repository into a new folder, by default beside the repository opened last. While git runs, the dialog shows
 * its progress, and Cancel stops the clone, which leaves nothing behind.
 */
export function CloneDialog({
  canPickFolder,
  onCloned,
  onCancel,
}: {
  canPickFolder: boolean;
  onCloned: (path: string) => void;
  onCancel: () => void;
}) {
  const settings = useQuery({ queryKey: queryKeys.settings, queryFn: fetchSettings });
  const sourceField = useRef<HTMLInputElement>(null);
  const [source, setSource] = useState('');
  const [typedFolder, setTypedFolder] = useState<string | null>(null);
  const [typedName, setTypedName] = useState<string | null>(null);
  const [running, setRunning] = useState(false);
  const [progress, setProgress] = useState<RemoteProgress | null>(null);
  const [error, setError] = useState<Error | null>(null);
  const clone = useRef<AbortController | null>(null);

  const defaultFolder = settings.data?.recentRepositories
    .map((repository) => parentFolderOf(repository.path))
    .find((parent) => parent !== null);
  const folder = (typedFolder ?? defaultFolder ?? '').trim();
  const name = (typedName ?? cloneNameOf(source)).trim();
  const complete = source.trim() !== '' && folder !== '' && name !== '';

  useEffect(() => {
    sourceField.current?.focus();
    return () => {
      clone.current?.abort();
    };
  }, []);

  const start = async () => {
    const controller = new AbortController();
    clone.current = controller;
    setRunning(true);
    setProgress(null);
    setError(null);
    const operationId = crypto.randomUUID();
    const subscription = subscribeProgress(cloneProgressUrl(operationId), setProgress);
    let path: string | null = null;
    try {
      await subscription.ready;
      path = await cloneRepository(source.trim(), folder, name, operationId, controller.signal);
    } catch (failure) {
      if (!controller.signal.aborted) {
        setError(failure instanceof Error ? failure : new Error(String(failure)));
      }
    }
    subscription.close();
    setRunning(false);
    if (path !== null && !controller.signal.aborted) {
      onCloned(path);
    }
  };

  const submit = (event: SyntheticEvent) => {
    event.preventDefault();
    if (complete && !running) {
      void start();
    }
  };

  return (
    <Modal width="w-[560px]" labelledBy="clone-title" onDismiss={running ? undefined : onCancel}>
      <form className="flex flex-col gap-2" onSubmit={submit}>
        <h2 id="clone-title" className="font-semibold">
          Clone a repository
        </h2>
        <label className="flex flex-col gap-1 text-small">
          Repository
          <input
            ref={sourceField}
            value={source}
            disabled={running}
            placeholder="https://host/project.git or user@host:project.git"
            spellCheck={false}
            autoComplete="off"
            className={inputClass}
            onChange={(event) => {
              setSource(event.target.value);
            }}
          />
        </label>
        <FolderField
          label="Create it in"
          value={typedFolder ?? defaultFolder ?? ''}
          placeholder="/path/to/projects"
          canPickFolder={canPickFolder}
          disabled={running}
          onChange={setTypedFolder}
        />
        <label className="flex flex-col gap-1 text-small">
          Name
          <input
            value={typedName ?? cloneNameOf(source)}
            disabled={running}
            spellCheck={false}
            autoComplete="off"
            className={inputClass}
            onChange={(event) => {
              setTypedName(event.target.value);
            }}
          />
        </label>
        <p className="text-small break-all text-muted">
          {complete && `The clone goes to ${joinPath(folder, name)}. `}
          Submodules are not cloned.
        </p>
        {running && (
          <div role="status" className="flex flex-col gap-1 text-small">
            <progress
              className="h-1.5 w-full accent-accent"
              max={100}
              value={progress?.percent ?? undefined}
              aria-label="Cloning"
            />
            <span className="truncate text-muted" title={progress?.text}>
              {progress?.text ?? 'Connecting…'}
            </span>
          </div>
        )}
        {error !== null && <ErrorMessage error={error} />}
        <div className="mt-2 flex justify-end gap-2">
          <button type="submit" disabled={!complete || running} className={submitClass}>
            Clone
          </button>
          <button
            type="button"
            className={buttonClass}
            onClick={() => {
              if (running) {
                clone.current?.abort();
              } else {
                onCancel();
              }
            }}
          >
            Cancel
          </button>
        </div>
      </form>
    </Modal>
  );
}
