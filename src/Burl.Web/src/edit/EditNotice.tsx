import { ErrorMessage } from '../ui/ErrorMessage';

const buttonClass = 'shrink-0 rounded-ui border border-border bg-bg px-2 text-small hover:bg-hover';

/**
 * States what stands between an edit and the file on disk: a newer version on disk (never applied over unsaved
 * changes), a deleted file, or a failed save.
 */
export function EditNotice({
  path,
  changedOnDisk,
  deletedOnDisk,
  saveError,
  onReload,
  onMerge,
  onDiscard,
  onDismissError,
}: {
  path: string;
  changedOnDisk: boolean;
  deletedOnDisk: boolean;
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
  return null;
}
