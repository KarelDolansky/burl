import { useMutation } from '@tanstack/react-query';
import { useEffect, useRef, useState, type SyntheticEvent } from 'react';
import { initializeRepository } from '../api/repositoryCreation';
import { ErrorMessage } from '../ui/ErrorMessage';
import { Modal } from '../ui/Modal';
import { FolderField } from './FolderField';

const buttonClass = 'h-7 rounded-ui border border-border px-3 hover:bg-hover disabled:text-muted';
const submitClass = 'h-7 rounded-ui border border-accent bg-accent px-3 text-accent-text disabled:opacity-50';

/** Makes a new or existing folder a repository without commits. */
export function NewRepositoryDialog({
  canPickFolder,
  onCreated,
  onCancel,
}: {
  canPickFolder: boolean;
  onCreated: (path: string) => void;
  onCancel: () => void;
}) {
  const folderField = useRef<HTMLInputElement>(null);
  const [folder, setFolder] = useState('');
  const create = useMutation({ mutationFn: initializeRepository, onSuccess: onCreated });

  useEffect(() => {
    folderField.current?.focus();
  }, []);

  const submit = (event: SyntheticEvent) => {
    event.preventDefault();
    if (folder.trim() !== '' && !create.isPending) {
      create.mutate(folder.trim());
    }
  };

  return (
    <Modal
      width="w-[560px]"
      labelledBy="new-repository-title"
      onDismiss={create.isPending ? undefined : onCancel}
    >
      <form className="flex flex-col gap-2" onSubmit={submit}>
        <h2 id="new-repository-title" className="font-semibold">
          Create a repository
        </h2>
        <FolderField
          label="Folder"
          value={folder}
          placeholder="/path/to/new-repository"
          canPickFolder={canPickFolder}
          disabled={create.isPending}
          inputRef={folderField}
          onChange={setFolder}
        />
        <p className="text-small text-muted">
          The folder is created when it does not exist. Files in it stay and show as untracked.
        </p>
        {create.error !== null && <ErrorMessage error={create.error} />}
        <div className="mt-2 flex justify-end gap-2">
          <button type="submit" disabled={folder.trim() === '' || create.isPending} className={submitClass}>
            Create
          </button>
          <button type="button" className={buttonClass} disabled={create.isPending} onClick={onCancel}>
            Cancel
          </button>
        </div>
      </form>
    </Modal>
  );
}
