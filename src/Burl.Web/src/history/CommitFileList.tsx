import { useMemo, useState } from 'react';
import type { CommitFileChange } from '../api/history';
import { usePreferences } from '../app/usePreferences';
import { ChangeList } from '../changes/ChangeList';
import { flatRows, treeRows } from '../changes/changeRows';
import { commitFiles } from './commitFiles';

/**
 * The files changed from `parent` (null: from nothing) to commit `id` as a flat list or tree with their line counts.
 * Selecting a file while a diff is open shows its diff; Enter, the "show diff" shortcut or a double click opens it.
 */
export function CommitFileList({
  label,
  id,
  parent,
  files,
  openedPath,
  onOpenFile,
}: {
  label: string;
  id: string;
  parent: string | null;
  files: readonly CommitFileChange[];
  /** The file whose diff is shown, if any. */
  openedPath: string | null;
  onOpenFile: (path: string) => void;
}) {
  const { preferences } = usePreferences();
  const tree = preferences?.changeListLayout === 'Tree';
  const [collapsed, setCollapsed] = useState<ReadonlySet<string>>(new Set());
  const [pickedFile, setPickedFile] = useState<string | null>(null);
  const selectedFile = openedPath === null ? pickedFile : `commit:${openedPath}`;
  const list = useMemo(() => commitFiles(id, parent, files), [id, parent, files]);
  // The pane header names the files, so the list leaves out its group row.
  const rows = useMemo(
    () =>
      (tree ? treeRows(list.groups, collapsed) : flatRows(list.groups)).filter((row) => row.kind !== 'group'),
    [tree, list, collapsed],
  );

  return (
    <ChangeList
      label={label}
      rows={rows}
      selectedKey={selectedFile}
      counts={list.counts}
      onSelect={(item) => {
        setPickedFile(item.key);
        if (openedPath !== null) {
          onOpenFile(item.path);
        }
      }}
      onOpen={(item) => {
        onOpenFile(item.path);
      }}
      onToggleDirectory={(key) => {
        setCollapsed((current) => {
          const next = new Set(current);
          if (!next.delete(key)) {
            next.add(key);
          }
          return next;
        });
      }}
    />
  );
}
