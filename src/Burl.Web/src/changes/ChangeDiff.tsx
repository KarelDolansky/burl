import { keepPreviousData, useQuery, useQueryClient } from '@tanstack/react-query';
import { lazy, Suspense, useEffect, useState } from 'react';
import { queryKeys } from '../api/queryKeys';
import { fetchBufferHunks, fetchFile, fetchHunks, type FileContent, type Hunk } from '../api/repositories';
import { useOpenInEditor } from '../app/useOpenInEditor';
import { useRepositoryAccess } from '../app/repositoryAccess';
import { usePreferences } from '../app/usePreferences';
import type { LinesSelection } from '../api/changes';
import { DiffView, type DiffStaging } from '../diff/DiffView';
import { isDirty, sameContent } from '../edit/editBuffers';
import { EditNotice } from '../edit/EditNotice';
import { saveBuffer, type SaveOutcome } from '../edit/saveBuffer';
import { useEditBuffer, useEditBuffers } from '../edit/useEditBuffers';
import type { Direction } from '../diff/navigation';
import { splitLines } from '../diff/unified';
import { DismissibleError } from '../ui/DismissibleError';
import { ErrorMessage } from '../ui/ErrorMessage';
import { useDebouncedValue } from '../ui/useDebouncedValue';
import type { ChangeItem } from './changeGroups';
import { diffSpec, type DiffSideSpec } from './diffSides';
import { editorViews } from '../app/editorViews';

function useSide(repoId: string, side: DiffSideSpec | null, full: boolean, encoding: string | null) {
  return useQuery({
    queryKey: queryKeys.file(repoId, side?.rev ?? '', side?.path ?? '', full, encoding),
    queryFn: () =>
      fetchFile(repoId, side?.rev ?? '', side?.path ?? '', {
        full,
        ...(encoding === null ? {} : { encoding }),
      }),
    enabled: side !== null,
  });
}

function addedHunks(content: FileContent | undefined): Hunk[] {
  const lines = splitLines(content?.text ?? '').length;
  return lines === 0 ? [] : [{ oldStart: 0, oldCount: 0, newStart: 1, newCount: lines }];
}

/**
 * Line staging of a modified file: unstaged changes are staged, staged ones unstaged. New, deleted and renamed files
 * are staged whole. The hunks must be git's exact ones, so it waits for a saved buffer and for whitespace to count.
 */
function stagingOf(
  item: ChangeItem,
  lineStaging:
    | { pending: boolean; onApply: (selection: LinesSelection, direction: 'stage' | 'unstage') => void }
    | undefined,
  state: { whitespace: string; bufferActive: boolean; hunks: Hunk[] | undefined },
): DiffStaging | undefined {
  const direction = item.group === 'unstaged' ? 'stage' : item.group === 'staged' ? 'unstage' : null;
  if (
    lineStaging === undefined ||
    direction === null ||
    item.type !== 'Modified' ||
    item.originalPath !== null
  ) {
    return undefined;
  }
  const { hunks } = state;
  const disabledReason =
    state.whitespace !== 'None'
      ? 'Show whitespace changes (do not ignore whitespace) to stage single lines.'
      : state.bufferActive
        ? 'Save the file first.'
        : lineStaging.pending
          ? 'Another change is running.'
          : hunks === undefined
            ? 'Loading the changes…'
            : null;
  return {
    verb: direction === 'stage' ? 'Stage' : 'Unstage',
    disabledReason,
    onApply: (selection) => {
      if (hunks !== undefined) {
        lineStaging.onApply({ path: item.path, hunks, ...selection }, direction);
      }
    },
  };
}

/** Whether a read of the working-tree side can be edited: decoded text read from disk, not an LFS object. */
function editableContent(
  content: FileContent | undefined,
): content is FileContent & { text: string; encoding: string; contentHash: string } {
  return (
    content?.kind === 'Text' &&
    content.text != null &&
    content.encoding != null &&
    content.contentHash != null &&
    content.lfs == null
  );
}

const MergeView = lazy(() => editorViews.mergeView().then((module) => ({ default: module.MergeView })));

let mergeCounter = 0;

/** Idle time before an edited buffer is compared with the old side again (plan 4.9 Editing). */
const bufferDiffDelay = 300;

/**
 * Loads both sides and the hunks of a selected change and shows them in the diff viewer. When the new side is the
 * working-tree file, it is edited through the repository's edit buffer: hunks follow the buffer, Ctrl+S saves it.
 */
export function ChangeDiff({
  repoId,
  item,
  hasCommits,
  entry,
  onNavigateFile,
  lineStaging,
}: {
  repoId: string;
  item: ChangeItem;
  hasCommits: boolean;
  entry: 'first' | 'last' | null;
  onNavigateFile: (direction: Direction) => boolean;
  /** Stages or unstages selected lines; absent where the list cannot change the repository. */
  lineStaging?: {
    pending: boolean;
    onApply: (selection: LinesSelection, direction: 'stage' | 'unstage') => void;
  };
}) {
  const { preferences } = usePreferences();
  const access = useRepositoryAccess();
  const editor = useOpenInEditor(repoId);
  const [fullKey, setFullKey] = useState<string | null>(null);
  const full = fullKey === item.key;
  const [picked, setPicked] = useState<{ key: string; encoding: string } | null>(null);
  const encoding = picked?.key === item.key ? picked.encoding : null;
  const spec = diffSpec(item, hasCommits);
  const whitespace = preferences?.whitespace ?? 'None';
  const old = useSide(repoId, spec.old, full, encoding);
  const current = useSide(repoId, spec.new, full, encoding);
  const hunks = useQuery({
    queryKey: queryKeys.hunks(repoId, spec.from, spec.to, item.path, spec.old?.path ?? null, whitespace),
    queryFn: () => fetchHunks(repoId, spec.from, spec.to, item.path, spec.old?.path ?? null, whitespace),
    enabled: spec.hunks === 'git' && preferences !== undefined,
  });

  const queryClient = useQueryClient();
  const buffers = useEditBuffers();
  const disk = current.data;
  const inWorkingTreeFile = spec.new?.rev === 'worktree';
  const canEdit = access.writable && inWorkingTreeFile && editableContent(disk);
  const buffer = useEditBuffer(repoId, item.path);
  const [saving, setSaving] = useState(false);
  const [saveError, setSaveError] = useState<{ key: string; error: Error } | null>(null);
  const [merging, setMerging] = useState<{ key: string; mine: string; id: number } | null>(null);

  useEffect(() => {
    if (canEdit && editableContent(disk)) {
      buffers.sync(repoId, item.path, {
        text: disk.text,
        hash: disk.contentHash,
        encoding: disk.encoding,
        hasByteOrderMark: disk.hasByteOrderMark,
      });
    }
  }, [buffers, repoId, item.path, canEdit, disk]);

  useEffect(
    () => () => {
      buffers.release(repoId, item.path);
    },
    [buffers, repoId, item.path],
  );

  const editing = canEdit && buffer !== undefined ? buffer : undefined;
  const diskText = disk?.text;
  const bufferActive =
    editing !== undefined && (typeof diskText !== 'string' || !sameContent(editing.text, diskText));
  const settledVersion = useDebouncedValue(editing?.version ?? 0, bufferDiffDelay);
  const oldPath = spec.old?.path ?? null;
  const bufferHunks = useQuery({
    queryKey: queryKeys.bufferHunks(
      repoId,
      spec.from,
      item.path,
      oldPath,
      whitespace,
      encoding,
      settledVersion,
    ),
    queryFn: () =>
      fetchBufferHunks(repoId, {
        from: spec.from,
        path: item.path,
        oldPath,
        content: buffers.get(repoId, item.path)?.text ?? '',
        whitespace,
        encoding,
      }),
    enabled: bufferActive && preferences !== undefined,
    placeholderData: keepPreviousData,
  });

  const save = async (): Promise<SaveOutcome | null> => {
    if (!canEdit || saving) {
      return null;
    }
    setSaving(true);
    setSaveError(null);
    try {
      return await saveBuffer(buffers, repoId, item.path);
    } catch (error) {
      setSaveError({ key: item.key, error: error instanceof Error ? error : new Error(String(error)) });
      return null;
    } finally {
      setSaving(false);
      void queryClient.invalidateQueries({ queryKey: queryKeys.repository(repoId) });
    }
  };

  const error = old.error ?? current.error ?? hunks.error;
  if (error !== null) {
    return (
      <div className="p-pad">
        <ErrorMessage error={error} />
      </div>
    );
  }
  const loaded =
    (spec.old === null || old.data !== undefined) &&
    (spec.new === null || current.data !== undefined) &&
    (spec.hunks === 'added' || hunks.data !== undefined);
  if (!loaded) {
    return <div className="flex flex-1 items-center justify-center bg-bg text-muted">Loading…</div>;
  }

  const inWorkingTree = spec.new !== null && (spec.new.rev === 'worktree' || spec.new.rev === 'index');
  const editorFailure = editor.failure?.path === item.path ? editor.failure.error : null;
  const diskHunks = spec.hunks === 'added' ? addedHunks(current.data) : (hunks.data?.hunks ?? []);
  const shownHunks = bufferActive ? (bufferHunks.data?.hunks ?? diskHunks) : diskHunks;
  const hunksCurrent = bufferActive
    ? settledVersion === editing.version && bufferHunks.data !== undefined && !bufferHunks.isPlaceholderData
    : spec.hunks === 'added' || hunks.data !== undefined;
  const staging = stagingOf(item, lineStaging, {
    whitespace,
    bufferActive,
    hunks: hunks.data?.hunks,
  });
  const mergeOf = merging?.key === item.key && editing !== undefined ? merging : null;
  const saveMerge = async () => {
    buffers.rebaseOnDisk(repoId, item.path);
    const outcome = await save();
    if (outcome === 'saved' || outcome === 'unchanged') {
      setMerging(null);
    }
  };
  const deletedOnDisk =
    isDirty(buffer) && item.group !== 'staged' && (spec.new === null || current.data?.kind === 'Missing');

  return (
    <div className="flex min-h-0 flex-1 flex-col">
      {editorFailure !== null && <DismissibleError error={editorFailure} onDismiss={editor.dismiss} />}
      <EditNotice
        path={item.path}
        changedOnDisk={mergeOf === null && editing?.changedOnDisk != null}
        deletedOnDisk={deletedOnDisk}
        saveError={saveError?.key === item.key ? saveError.error : null}
        onReload={() => {
          buffers.reload(repoId, item.path);
        }}
        onMerge={() => {
          mergeCounter += 1;
          setMerging({ key: item.key, mine: editing?.text ?? '', id: mergeCounter });
        }}
        onDiscard={() => {
          buffers.discard(repoId, item.path);
        }}
        onDismissError={() => {
          setSaveError(null);
        }}
      />
      {mergeOf !== null && editing !== undefined && preferences !== undefined ? (
        <Suspense
          fallback={<div className="flex flex-1 items-center justify-center bg-bg text-muted">Loading…</div>}
        >
          <MergeView
            repoId={repoId}
            path={item.path}
            disk={editing.changedOnDisk ?? editing.base}
            mine={{ text: mergeOf.mine, id: mergeOf.id }}
            result={editing.text}
            version={editing.version}
            preferences={preferences}
            saving={saving}
            onResultChange={(text) => {
              buffers.edit(repoId, item.path, text);
            }}
            onSave={() => {
              void saveMerge();
            }}
            onCancel={() => {
              setMerging(null);
            }}
          />
        </Suspense>
      ) : (
        <DiffView
          fileKey={item.key}
          title={item.path}
          old={spec.old === null || old.data === undefined ? null : { ...spec.old, content: old.data }}
          current={
            spec.new === null || current.data === undefined ? null : { ...spec.new, content: current.data }
          }
          hunks={shownHunks}
          isBinary={spec.hunks === 'git' && hunks.data?.isBinary === true}
          entry={entry}
          onNavigateFile={onNavigateFile}
          onLoadFull={() => {
            setFullKey(item.key);
          }}
          pickedEncoding={encoding}
          onPickEncoding={(name) => {
            setPicked(name === null ? null : { key: item.key, encoding: name });
          }}
          staging={staging}
          editing={
            editing === undefined
              ? undefined
              : {
                  text: editing.text,
                  dirty: isDirty(editing),
                  saving,
                  onChange: (text) => {
                    buffers.edit(repoId, item.path, text);
                  },
                  onSave: () => {
                    void save();
                  },
                  collapseHunks: diskHunks,
                  hunksCurrent,
                }
          }
          onOpenInEditor={
            inWorkingTree && access.onThisComputer
              ? (line) => {
                  editor.open(item.path, line);
                }
              : undefined
          }
        />
      )}
    </div>
  );
}
