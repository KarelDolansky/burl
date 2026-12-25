import { useMemo, useState } from 'react';
import { useGitHub } from '../github/useGitHub';
import type { CommitFileChange } from '../api/history';
import { useItemActions } from '../app/useItemActions';
import { usePreferences } from '../app/usePreferences';
import type { ChangeItem } from '../changes/changeGroups';
import { ChangeList } from '../changes/ChangeList';
import { flatRows, treeRows } from '../changes/changeRows';
import { ContextMenu } from '../ui/ContextMenu';
import { DismissibleError } from '../ui/DismissibleError';
import { useSelectionAhead } from '../ui/useSelectionAhead';
import { commitFiles } from './commitFiles';

/**
 * The files changed from `parent` (null: from nothing) to commit `id` as a flat list or tree with their line counts.
 * Selecting a file while a diff is open shows its diff; Enter, the "show diff" shortcut or a double click opens it.
 * `Ctrl+C` copies the path; the context menu also opens the working-tree file or its folder.
 */
export function CommitFileList({
  repoId,
  label,
  viewList = false,
  id,
  parent,
  files,
  openedPath,
  onOpenFile,
  webCommit,
}: {
  repoId: string;
  label: string;
  /** It is the main list of its view, which gets the focus when a shortcut opens the view. */
  viewList?: boolean;
  id: string;
  parent: string | null;
  files: readonly CommitFileChange[];
  /** The commit whose files open on GitHub from the context menu; none for a stash, which is not pushed. */
  webCommit?: string;
  /** The file whose diff is shown, if any. */
  openedPath: string | null;
  onOpenFile: (path: string) => void;
}) {
  const { preferences } = usePreferences();
  const tree = preferences?.changeListLayout === 'Tree';
  const [collapsed, setCollapsed] = useState<ReadonlySet<string>>(new Set());
  const [pickedFile, setPickedFile] = useState<string | null>(null);
  const [menu, setMenu] = useState<{ item: ChangeItem; x: number; y: number } | null>(null);
  const itemActions = useItemActions(repoId);
  const gitHub = useGitHub(repoId);
  const { ahead, move } = useSelectionAhead(openedPath, onOpenFile);
  const selectedFile = openedPath === null ? pickedFile : `commit:${ahead ?? openedPath}`;
  const list = useMemo(() => commitFiles(id, parent, files), [id, parent, files]);
  // The pane header names the files, so the list leaves out its group row.
  const rows = useMemo(
    () =>
      (tree ? treeRows(list.groups, collapsed) : flatRows(list.groups)).filter((row) => row.kind !== 'group'),
    [tree, list, collapsed],
  );

  return (
    <>
      {itemActions.failure !== null && (
        <DismissibleError error={itemActions.failure} onDismiss={itemActions.dismiss} />
      )}
      {gitHub.failure !== null && <DismissibleError error={gitHub.failure} onDismiss={gitHub.dismiss} />}
      <ChangeList
        label={label}
        viewList={viewList}
        rows={rows}
        selectedKey={selectedFile}
        counts={list.counts}
        onSelect={(item) => {
          setPickedFile(item.key);
          if (openedPath !== null) {
            move(item.path);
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
        onContextMenu={(item, position) => {
          setMenu({ item, ...position });
        }}
        onCopy={(item) => {
          itemActions.copy(item.path);
        }}
      />
      {menu !== null && (
        <ContextMenu
          x={menu.x}
          y={menu.y}
          label={menu.item.path}
          actions={[
            ...itemActions.pathActions(menu.item.path, menu.item.isDirectory),
            ...(webCommit === undefined || menu.item.isDirectory || menu.item.type === 'Deleted'
              ? []
              : gitHub.fileActions(webCommit, menu.item.path)),
          ]}
          onClose={() => {
            setMenu(null);
          }}
        />
      )}
    </>
  );
}
