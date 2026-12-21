import { useMemo, useState } from 'react';
import type { CommitFileChange } from '../api/history';
import { usePreferences } from '../app/usePreferences';
import { ChangeDiff } from '../changes/ChangeDiff';
import { flatRows, treeRows, visibleItems } from '../changes/changeRows';
import type { Direction } from '../diff/navigation';
import { ErrorMessage } from '../ui/ErrorMessage';
import { PaneHeader } from '../ui/PaneHeader';
import { commitFiles } from './commitFiles';

/**
 * The diff of one file changed from `parent` (null: from nothing) to commit `id`, in place of a list. F7 at the last
 * change goes on to the next file in the order of the file list (all directories open in the tree layout).
 */
export function FileDiffPane({
  repoId,
  id,
  parent,
  files,
  error,
  path,
  backLabel,
  onOpen,
  onClose,
}: {
  repoId: string;
  id: string;
  parent: string | null;
  /** The changed files; undefined while they load. */
  files: readonly CommitFileChange[] | undefined;
  error: Error | null;
  path: string;
  /** Text of the button that closes the diff. */
  backLabel: string;
  onOpen: (path: string) => void;
  onClose: () => void;
}) {
  const { preferences } = usePreferences();
  const tree = preferences?.changeListLayout === 'Tree';
  const items = useMemo(() => {
    const { groups } = commitFiles(id, parent, files ?? []);
    return visibleItems(tree ? treeRows(groups, new Set()) : flatRows(groups));
  }, [id, parent, files, tree]);
  const [entry, setEntry] = useState<{ key: string; at: 'first' | 'last' } | null>(null);
  const item = items.find((candidate) => candidate.path === path);

  const navigateFile = (direction: Direction) => {
    const target = item === undefined ? undefined : items[items.indexOf(item) + direction];
    if (target === undefined) {
      return false;
    }
    setEntry({ key: target.key, at: direction === 1 ? 'first' : 'last' });
    onOpen(target.path);
    return true;
  };

  return (
    <section aria-label="Diff of the commit file" className="flex min-h-0 flex-1 flex-col">
      <PaneHeader title="Diff" detail={`${id.slice(0, 7)} · ${path}`}>
        <button
          type="button"
          className="h-5 rounded-ui border border-border bg-bg px-2 hover:bg-hover"
          onClick={onClose}
        >
          {backLabel}
        </button>
      </PaneHeader>
      {error !== null && (
        <div className="p-pad">
          <ErrorMessage error={error} />
        </div>
      )}
      {files !== undefined && item === undefined && (
        <p className="p-pad text-muted">{path} is not changed here.</p>
      )}
      {item !== undefined && (
        <ChangeDiff
          key={item.key}
          repoId={repoId}
          item={item}
          hasCommits
          entry={entry?.key === item.key ? entry.at : null}
          onNavigateFile={navigateFile}
        />
      )}
    </section>
  );
}
