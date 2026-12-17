import { useEffect, useRef, useState, type KeyboardEvent } from 'react';
import { ErrorMessage } from '../ui/ErrorMessage';
import { saveBuffer } from './saveBuffer';
import { useEditBuffers } from './useEditBuffers';

const buttonClass = 'h-7 rounded-ui border border-border px-3 hover:bg-hover disabled:text-muted';

/**
 * Asks what to do with unsaved changes before they would be lost: save them all, discard them, or cancel. A file
 * that changed on disk or cannot be saved stops the action, so nothing is lost without the user seeing it.
 */
export function UnsavedChangesDialog({
  repoId,
  paths,
  action,
  onProceed,
  onCancel,
}: {
  repoId: string;
  paths: readonly string[];
  /** What happens afterwards, for the title: "Close example". */
  action: string;
  onProceed: () => void;
  onCancel: () => void;
}) {
  const buffers = useEditBuffers();
  const first = useRef<HTMLButtonElement>(null);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<Error | null>(null);

  useEffect(() => {
    first.current?.focus();
  }, []);

  const saveAll = async () => {
    setBusy(true);
    setProblem(null);
    try {
      for (const path of paths) {
        if ((await saveBuffer(buffers, repoId, path)) === 'changed-on-disk') {
          setProblem(
            new Error(`${path} changed on disk while you were editing. Open it to decide what to keep.`),
          );
          return;
        }
      }
      onProceed();
    } catch (error) {
      setProblem(error instanceof Error ? error : new Error(String(error)));
    } finally {
      setBusy(false);
    }
  };

  const onKeyDown = (event: KeyboardEvent) => {
    if (event.key === 'Escape' && !busy) {
      event.preventDefault();
      onCancel();
    }
  };

  return (
    <div className="fixed inset-0 z-50 flex items-start justify-center bg-black/30 pt-[18vh]">
      <div
        role="alertdialog"
        aria-modal="true"
        aria-labelledby="unsaved-title"
        aria-describedby="unsaved-files"
        className="flex w-[480px] max-w-[calc(100vw-2rem)] flex-col gap-2 rounded-ui border border-border bg-panel p-4 shadow-lg"
        onKeyDown={onKeyDown}
      >
        <h2 id="unsaved-title" className="font-semibold">
          {action}: save your changes?
        </h2>
        <div id="unsaved-files">
          <p className="text-muted">
            {paths.length === 1
              ? 'This file has unsaved changes:'
              : `${String(paths.length)} files have unsaved changes:`}
          </p>
          <ul className="mt-1 max-h-40 overflow-y-auto font-mono text-small">
            {paths.map((path) => (
              <li key={path} className="truncate" title={path}>
                {path}
              </li>
            ))}
          </ul>
        </div>
        {problem !== null && <ErrorMessage error={problem} />}
        <div className="mt-2 flex justify-end gap-2">
          <button
            ref={first}
            type="button"
            disabled={busy}
            className={`${buttonClass} border-accent bg-accent text-accent-text hover:bg-accent`}
            onClick={() => {
              void saveAll();
            }}
          >
            {busy ? 'Saving…' : paths.length === 1 ? 'Save' : 'Save all'}
          </button>
          <button
            type="button"
            disabled={busy}
            className={buttonClass}
            onClick={() => {
              for (const path of paths) {
                buffers.discard(repoId, path);
              }
              onProceed();
            }}
          >
            Discard
          </button>
          <button type="button" disabled={busy} className={buttonClass} onClick={onCancel}>
            Cancel
          </button>
        </div>
      </div>
    </div>
  );
}
