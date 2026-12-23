import { useEffect, useRef } from 'react';
import type { Preferences } from '../api/settings';
import { swapSides } from '../diff/hunks';
import { revertHunk } from '../diff/revert';
import { useCommand } from '../keyboard/useCommand';
import { MergePanes } from './MergePanes';
import { useMergeHunks } from './useMergeHunks';

const buttonClass =
  'rounded-ui border border-border bg-bg px-2 text-small hover:bg-hover disabled:opacity-50';

/**
 * Merges an unsaved edit with a newer version of the file on disk (4.9 Conflicts): the version on disk on the left,
 * the result in the middle, the edit as it was when the merge started on the right. The result starts as the edit;
 * the arrows copy a hunk from either side into it, and it can be edited directly. Saving writes the result over the
 * version on disk shown on the left; until then the edit stays as it was.
 */
export function MergeView({
  repoId,
  path,
  disk,
  mine,
  result,
  version,
  preferences,
  saving,
  onResultChange,
  onSave,
  onCancel,
}: {
  repoId: string;
  path: string;
  disk: { text: string; hash: string };
  mine: { text: string; id: number };
  result: string;
  /** Counts edits of the result. */
  version: number;
  preferences: Preferences;
  saving: boolean;
  onResultChange: (text: string) => void;
  onSave: () => void;
  onCancel: () => void;
}) {
  const latest = useRef(result);
  useEffect(() => {
    latest.current = result;
  });
  const { whitespace } = preferences;
  const left = useMergeHunks(
    repoId,
    path,
    { name: 'disk', identity: disk.hash },
    () => ({ oldContent: disk.text, newContent: latest.current }),
    whitespace,
    version,
  );
  const right = useMergeHunks(
    repoId,
    path,
    { name: 'mine', identity: String(mine.id) },
    () => ({ oldContent: latest.current, newContent: mine.text }),
    whitespace,
    version,
  );
  useCommand('file.save', onSave);
  const error = left.error ?? right.error;

  return (
    <div className="flex min-h-0 flex-1 flex-col" role="region" aria-label={`Merge ${path}`}>
      <div className="flex items-center gap-2 border-b border-border px-pad py-1 text-small">
        <span className="min-w-0 flex-1 truncate">
          <span className="font-semibold">{path}</span>: take changes from the file on disk (») or from your
          edit («) into the result, or edit it. Saving replaces the file on disk.
        </span>
        <button type="button" className={buttonClass} onClick={onCancel}>
          Cancel
        </button>
        <button
          type="button"
          className="rounded-ui bg-accent px-2 text-small text-accent-text disabled:opacity-50"
          disabled={saving}
          onClick={onSave}
        >
          Save result
        </button>
      </div>
      {error !== null && (
        <div role="alert" className="border-b border-border bg-del-bg px-pad py-1 text-small">
          {error.message}
        </div>
      )}
      <MergePanes
        path={path}
        left={{
          name: 'disk',
          label: 'On disk',
          text: disk.text,
          hunks: left.hunks,
          take: left.current
            ? {
                label: (index) => `Take change ${String(index + 1)} from disk`,
                title: 'Take this change from the file on disk (Ctrl+Z undoes it)',
                edit: (index, text, lineBreak) => {
                  const hunk = left.hunks[index];
                  return hunk === undefined ? null : revertHunk(hunk, disk.text, text, lineBreak);
                },
              }
            : null,
        }}
        right={{
          name: 'mine',
          label: 'Your edit',
          text: mine.text,
          hunks: right.hunks,
          take: right.current
            ? {
                label: (index) => `Take change ${String(index + 1)} from your edit`,
                title: 'Take this change from your edit (Ctrl+Z undoes it)',
                edit: (index, text, lineBreak) => {
                  const hunk = right.hunks[index];
                  return hunk === undefined ? null : revertHunk(swapSides(hunk), mine.text, text, lineBreak);
                },
              }
            : null,
        }}
        result={result}
        resultLabel="Result"
        readOnly={saving}
        preferences={preferences}
        onResultChange={onResultChange}
      />
    </div>
  );
}
