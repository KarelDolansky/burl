import { ErrorMessage } from '../ui/ErrorMessage';

const buttonClass = 'shrink-0 rounded-ui border border-border bg-bg px-2 text-small hover:bg-hover';

/**
 * States what stands between an edit and the file on disk: a newer version on disk (never applied over unsaved
 * changes), a deleted file, a failed save, or bytes the shown encoding cannot keep.
 */
export function EditNotice({
  path,
  changedOnDisk,
  deletedOnDisk,
  lossyEncoding,
  saveError,
  onReload,
  onMerge,
  onDiscard,
  onDismissError,
}: {
  path: string;
  changedOnDisk: boolean;
  deletedOnDisk: boolean;
  /** The encoding the file is shown in when saving in it would change bytes the user did not touch. */
  lossyEncoding: string | null;
  saveError: Error | null;
  onReload: () => void;
  onMerge: () => void;
  onDiscard: () => void;
  onDismissError: () => void;
}) {
  if (deletedOnDisk) {
    return (
      <div
        role="alert"
        className="flex items-center gap-2 border-b border-border bg-del-bg px-pad py-1 text-small"
      >
        <span className="min-w-0 flex-1">
          {path} was deleted on disk. Your unsaved changes are still here; saving cannot recreate the file.
        </span>
        <button type="button" className={buttonClass} onClick={onDiscard}>
          Discard my changes
        </button>
      </div>
    );
  }
  if (changedOnDisk) {
    return (
      <div
        role="alert"
        className="flex items-center gap-2 border-b border-border bg-mod-bg px-pad py-1 text-small"
      >
        <span className="min-w-0 flex-1">
          {path} changed on disk while you were editing. Your changes are not saved.
        </span>
        <button type="button" className={buttonClass} onClick={onMerge}>
          Merge…
        </button>
        <button
          type="button"
          className={buttonClass}
          onClick={onReload}
          title="Discards your unsaved changes"
        >
          Reload from disk
        </button>
      </div>
    );
  }
  if (saveError !== null) {
    return (
      <div className="flex items-start gap-2 border-b border-border p-pad">
        <div className="flex-1">
          <ErrorMessage error={saveError} />
        </div>
        <button type="button" className={buttonClass} onClick={onDismissError}>
          Dismiss
        </button>
      </div>
    );
  }
  if (lossyEncoding !== null) {
    return (
      <div role="status" className="border-b border-border bg-mod-bg px-pad py-1 text-small">
        Read-only: some bytes of this file are not valid {lossyEncoding}, and saving would replace them.
        Choose another encoding to edit the file.
      </div>
    );
  }
  return null;
}
