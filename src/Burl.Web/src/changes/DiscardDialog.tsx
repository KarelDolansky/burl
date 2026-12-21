import { useEffect, useRef, type KeyboardEvent } from 'react';

const buttonClass = 'h-7 rounded-ui border border-border px-3 hover:bg-hover disabled:text-muted';

function megabytes(bytes: number): string {
  return `${(bytes / (1024 * 1024)).toFixed(1)} MB`;
}

/**
 * Confirms a discard. Without `oversized` it says the discard can be undone; with it, that the files are too large
 * to keep a copy and the discard would be final. Cancel has the focus, so Enter alone loses nothing.
 */
export function DiscardDialog({
  paths,
  dirtyPaths,
  oversized,
  onConfirm,
  onCancel,
}: {
  /** The selected files or untracked directories (ending with `/`). */
  paths: readonly string[];
  /** Files with unsaved edits in Burl, which are dropped too. */
  dirtyPaths: ReadonlySet<string>;
  oversized?: { totalBytes: number; maxBytes: number };
  onConfirm: () => void;
  onCancel: () => void;
}) {
  const cancel = useRef<HTMLButtonElement>(null);
  const unsaved = paths.some((path) => dirtyPaths.has(path));

  useEffect(() => {
    cancel.current?.focus();
  }, []);

  const onKeyDown = (event: KeyboardEvent) => {
    if (event.key === 'Escape') {
      event.preventDefault();
      onCancel();
    }
  };

  return (
    <div className="fixed inset-0 z-50 flex items-start justify-center bg-black/30 pt-[18vh]">
      <div
        role="alertdialog"
        aria-modal="true"
        aria-labelledby="discard-title"
        aria-describedby="discard-detail"
        className="flex w-[480px] max-w-[calc(100vw-2rem)] flex-col gap-2 rounded-ui border border-border bg-panel p-4 shadow-lg"
        onKeyDown={onKeyDown}
      >
        <h2 id="discard-title" className="font-semibold">
          {oversized === undefined ? 'Discard changes?' : 'Discard without undo?'}
        </h2>
        <div id="discard-detail" className="flex flex-col gap-1">
          <ul className="max-h-40 overflow-y-auto font-mono text-small">
            {paths.map((path) => (
              <li key={path} className="truncate" title={path}>
                {path}
              </li>
            ))}
          </ul>
          <p className="text-muted">
            Changed files go back to their staged or committed version and untracked files are deleted. Staged
            changes stay.
          </p>
          {oversized === undefined ? (
            <p className="text-muted">You can undo this.</p>
          ) : (
            <p>
              The files are too large to keep a copy ({megabytes(oversized.totalBytes)}, the limit is{' '}
              {megabytes(oversized.maxBytes)}). This cannot be undone.
            </p>
          )}
          {unsaved && <p>Unsaved edits of these files are lost too.</p>}
        </div>
        <div className="mt-2 flex justify-end gap-2">
          <button type="button" className={`${buttonClass} border-del-strong bg-del-bg`} onClick={onConfirm}>
            {oversized === undefined ? 'Discard' : 'Discard without undo'}
          </button>
          <button ref={cancel} type="button" className={buttonClass} onClick={onCancel}>
            Cancel
          </button>
        </div>
      </div>
    </div>
  );
}
