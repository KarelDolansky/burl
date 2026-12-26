import { hashKey, keepPreviousData, useQuery, useQueryClient, type QueryKey } from '@tanstack/react-query';
import { useEffect, useMemo, useState } from 'react';
import { queryKeys } from '../api/queryKeys';
import { askedAt } from '../api/reads';
import { refreshRepository } from '../api/refreshRepository';
import { fetchBufferHunks, fetchFile, fetchHunks, type FileContent, type Hunk } from '../api/repositories';
import { useOpenInEditor } from '../app/useOpenInEditor';
import { useRepositoryAccess } from '../app/repositoryAccess';
import { usePreferences } from '../app/usePreferences';
import { useRepositoryState } from '../app/useRepositoryState';
import type { LinesSelection } from '../api/changes';
import type { ConflictSide } from '../api/operations';
import { isShownAsText } from '../diff/contentDescription';
import { DiffView, type DiffStaging } from '../diff/DiffView';
import { editorHunks, gitSelection } from '../diff/gitLines';
import { isDirty, sameContent, type DiskVersion } from '../edit/editBuffers';
import { EditNotice } from '../edit/EditNotice';
import { saveBuffer, saveMerge, type SaveOutcome } from '../edit/saveBuffer';
import { useEditBuffer, useEditBuffers, useIsSaving } from '../edit/useEditBuffers';
import type { Direction } from '../diff/navigation';
import { splitLines } from '../diff/unified';
import { DismissibleError } from '../ui/DismissibleError';
import { ErrorMessage } from '../ui/ErrorMessage';
import { useDebouncedValue } from '../ui/useDebouncedValue';
import type { ChangeItem } from './changeGroups';
import { ConflictBar } from './ConflictBar';
import { useCollapseHunks } from './useCollapseHunks';
import { conflictSides, diffSpec, type DiffSideSpec } from './diffSides';
import { editorViews } from '../app/editorViews';

/**
 * The number of leading parts of a `file` and of a `hunks` query key that name the content; the parts after them
 * only say how to read it (size limit and encoding, whitespace and size limit).
 */
const contentKeyLength = { file: 5, hunks: 7 };

/** Placeholder data that keeps the same content on screen while it is read again in another way. */
function keepSameContent(queryKey: QueryKey, length: number) {
  return <T,>(previous: T | undefined, previousQuery: { queryKey: QueryKey } | undefined): T | undefined =>
    previousQuery !== undefined &&
    hashKey(previousQuery.queryKey.slice(0, length)) === hashKey(queryKey.slice(0, length))
      ? previous
      : undefined;
}

function useSide(repoId: string, side: DiffSideSpec | null, full: boolean, encoding: string | null) {
  const queryKey = queryKeys.file(repoId, side?.rev ?? '', side?.path ?? '', full, encoding);
  return useQuery({
    queryKey,
    queryFn: ({ signal }) =>
      fetchFile(
        repoId,
        side?.rev ?? '',
        side?.path ?? '',
        { full, ...(encoding === null ? {} : { encoding }) },
        signal,
      ),
    enabled: side !== null,
    placeholderData: keepSameContent(queryKey, contentKeyLength.file),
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
  state: {
    whitespace: string;
    bufferActive: boolean;
    /** git's hunks between the two texts. */
    hunks: Hunk[] | undefined;
    /** git stores another form of the file, whose lines these are not. */
    isConverted: boolean;
    oldText: string;
    newText: string;
  },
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
  const disabledReason = state.isConverted
    ? `Git stores another form of this file, so it can only be ${direction === 'stage' ? 'staged' : 'unstaged'} whole.`
    : state.whitespace !== 'None'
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
        const lines = gitSelection(selection, state.oldText, state.newText);
        lineStaging.onApply({ path: item.path, hunks, ...lines }, direction);
      }
    },
  };
}

type TextOnDisk = FileContent & { text: string; encoding: string; contentHash: string };

/** Whether a read of the working-tree side is decoded text read from disk, not an LFS object. */
function isTextOnDisk(content: FileContent | undefined): content is TextOnDisk {
  return (
    content?.kind === 'Text' &&
    content.text != null &&
    content.encoding != null &&
    content.contentHash != null &&
    content.lfs == null
  );
}

const MergeView = editorViews.mergeView.View;
const ConflictView = editorViews.conflictView.View;

/** The text of one version of a conflicted file, or null when it is not text that can be merged. */
function conflictText(content: FileContent | undefined): string | null {
  return content?.kind === 'Text' && content.lfs == null ? (content.text ?? null) : null;
}

let mergeCounter = 0;

/** A merge of an unsaved edit with a newer version on disk. It is apart from the edit until it is saved. */
interface Merge {
  id: number;
  /** The edit as it was when the merge started. */
  mine: string;
  result: string;
  /** Counts edits of the result. */
  version: number;
}

/** Idle time before an edited buffer is compared with the old side again. */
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
  resolving,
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
  /** Resolves a conflicted file; absent where the list cannot change the repository. */
  resolving?: {
    pending: boolean;
    onResolve: (path: string) => void;
    onTake: (side: ConflictSide) => void;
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
  const versions = conflictSides(item);
  const head = useSide(repoId, versions?.head ?? null, full, encoding);
  const incoming = useSide(repoId, versions?.incoming ?? null, full, encoding);
  const [conflictLayout, setConflictLayout] = useRepositoryState<'merge' | 'diff'>(
    repoId,
    'conflict-layout',
    'merge',
  );
  const hunksKey = queryKeys.hunks(
    repoId,
    spec.from,
    spec.to,
    item.path,
    spec.old?.path ?? null,
    whitespace,
    full,
  );
  const hunks = useQuery({
    queryKey: hunksKey,
    queryFn: ({ signal }) =>
      fetchHunks(repoId, spec.from, spec.to, item.path, spec.old?.path ?? null, whitespace, full, signal),
    enabled: spec.hunks === 'git' && preferences !== undefined,
    placeholderData: keepSameContent(hunksKey, contentKeyLength.hunks),
  });

  const queryClient = useQueryClient();
  const buffers = useEditBuffers();
  const { data: disk, dataUpdatedAt: diskReadAt } = current;
  const inWorkingTreeFile = spec.new?.rev === 'worktree';
  const textOnDisk = access.writable && inWorkingTreeFile && isTextOnDisk(disk) ? disk : null;
  const canEdit = textOnDisk !== null && !textOnDisk.isLossy;
  const buffer = useEditBuffer(repoId, item.path);
  const saving = useIsSaving(repoId, item.path);
  const [saveError, setSaveError] = useState<{ key: string; error: Error } | null>(null);
  const [merging, setMerging] = useRepositoryState<Merge | null>(repoId, `merge:${item.path}`, null);

  useEffect(() => {
    if (canEdit) {
      const read = queryClient.getQueryCache().find({
        queryKey: queryKeys.file(repoId, 'worktree', item.path, full, encoding),
      });
      buffers.sync(
        repoId,
        item.path,
        {
          text: textOnDisk.text,
          hash: textOnDisk.contentHash,
          encoding: textOnDisk.encoding,
          hasByteOrderMark: textOnDisk.hasByteOrderMark,
        },
        read === undefined ? undefined : askedAt(read),
      );
    }
  }, [buffers, queryClient, repoId, item.path, full, encoding, canEdit, textOnDisk, diskReadAt]);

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
    queryFn: ({ signal }) =>
      fetchBufferHunks(
        repoId,
        {
          from: spec.from,
          path: item.path,
          oldPath,
          content: buffers.get(repoId, item.path)?.text ?? '',
          whitespace,
          encoding,
        },
        signal,
      ),
    enabled: bufferActive && preferences !== undefined,
    placeholderData: keepPreviousData,
  });

  const added = spec.hunks === 'added';
  const oldText = old.data?.text ?? '';
  const newText = disk?.text ?? '';
  const isConverted = hunks.data?.isConverted === true;
  const diskHunks = useMemo(() => {
    const compared = hunks.data?.hunks ?? [];
    return added ? addedHunks(disk) : isConverted ? compared : editorHunks(compared, oldText, newText);
  }, [added, disk, hunks.data?.hunks, isConverted, oldText, newText]);
  const shownHunks = bufferActive ? (bufferHunks.data?.hunks ?? diskHunks) : diskHunks;
  const hunksCurrent = bufferActive
    ? settledVersion === editing.version && bufferHunks.data !== undefined && !bufferHunks.isPlaceholderData
    : added || (hunks.data !== undefined && !hunks.isPlaceholderData);
  const mergeOf = editing !== undefined && merging?.mine === editing.text ? merging : null;
  const collapseHunks = useCollapseHunks(
    diskHunks,
    bufferActive ? { hunks: hunksCurrent && !bufferHunks.isFetching ? shownHunks : null } : null,
    JSON.stringify([
      item.key,
      preferences?.contextLines,
      preferences?.collapseUnchanged,
      preferences?.syntaxHighlighting,
      preferences?.diffLayout,
      mergeOf === null,
    ]),
  );

  const save = async (write: () => Promise<SaveOutcome>): Promise<SaveOutcome | null> => {
    if (!canEdit) {
      return null;
    }
    setSaveError(null);
    try {
      return await write();
    } catch (error) {
      setSaveError({ key: item.key, error: error instanceof Error ? error : new Error(String(error)) });
      return null;
    } finally {
      void refreshRepository(queryClient, repoId);
    }
  };

  const error = old.error ?? current.error ?? hunks.error ?? head.error ?? incoming.error;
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
    (spec.hunks === 'added' || hunks.data !== undefined) &&
    (versions === null || (head.data !== undefined && incoming.data !== undefined));
  if (!loaded) {
    return <div className="flex flex-1 items-center justify-center bg-bg text-muted">Loading…</div>;
  }

  const inWorkingTree = spec.new !== null && (spec.new.rev === 'worktree' || spec.new.rev === 'index');
  const editorFailure = editor.failure?.path === item.path ? editor.failure.error : null;
  const staging =
    isShownAsText(old.data) && isShownAsText(current.data)
      ? stagingOf(item, lineStaging, {
          whitespace,
          bufferActive,
          hunks: hunks.isPlaceholderData ? undefined : hunks.data?.hunks,
          isConverted,
          oldText,
          newText,
        })
      : undefined;
  const saveMergeOf = async (disk: DiskVersion, result: string) => {
    if (saving) {
      return;
    }
    const outcome = await save(() => saveMerge(buffers, repoId, item.path, disk, result));
    if (outcome === 'saved' || outcome === 'unchanged') {
      setMerging(null);
    }
  };
  const headText = conflictText(head.data);
  const incomingText = conflictText(incoming.data);
  const conflictVersions =
    editing !== undefined && resolving !== undefined && headText !== null && incomingText !== null
      ? {
          head: { text: headText, id: `${item.conflictObjects?.head ?? ''}:${encoding ?? ''}` },
          incoming: { text: incomingText, id: `${item.conflictObjects?.incoming ?? ''}:${encoding ?? ''}` },
        }
      : null;
  const openInEditor =
    inWorkingTree && access.onThisComputer
      ? (line: number) => {
          editor.open(item.path, line);
        }
      : undefined;
  const saveEdit = () => save(() => saveBuffer(buffers, repoId, item.path));
  const saveAndResolve = () => {
    if (!isDirty(editing)) {
      resolving?.onResolve(item.path);
      return;
    }
    void saveEdit().then((outcome) => {
      if (outcome === 'saved' || outcome === 'unchanged') {
        resolving?.onResolve(item.path);
      }
    });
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
        lossyEncoding={textOnDisk?.isLossy === true ? textOnDisk.encoding : null}
        saveError={saveError?.key === item.key ? saveError.error : null}
        onReload={() => {
          buffers.reload(repoId, item.path);
        }}
        onMerge={() => {
          mergeCounter += 1;
          const mine = editing?.text ?? '';
          setMerging({ id: mergeCounter, mine, result: mine, version: 0 });
        }}
        onDiscard={() => {
          buffers.discard(repoId, item.path);
        }}
        onDismissError={() => {
          setSaveError(null);
        }}
      />
      {item.group === 'conflicts' &&
        mergeOf === null &&
        (conflictVersions === null || conflictLayout === 'diff') && (
          <ConflictBar
            item={item}
            missing={current.data?.kind === 'Missing'}
            pending={resolving?.pending === true}
            onMergeView={
              conflictVersions === null
                ? undefined
                : () => {
                    setConflictLayout('merge');
                  }
            }
            onTake={resolving?.onTake}
            onResolve={resolving === undefined ? undefined : saveAndResolve}
          />
        )}
      {mergeOf !== null && editing !== undefined && preferences !== undefined ? (
        <MergeView
          repoId={repoId}
          path={item.path}
          disk={editing.changedOnDisk ?? editing.base}
          mine={{ text: mergeOf.mine, id: mergeOf.id }}
          result={mergeOf.result}
          version={mergeOf.version}
          preferences={preferences}
          saving={saving}
          onResultChange={(text) => {
            setMerging((current) =>
              current === null ? null : { ...current, result: text, version: current.version + 1 },
            );
          }}
          onSave={() => {
            void saveMergeOf(editing.changedOnDisk ?? editing.base, mergeOf.result);
          }}
          onCancel={() => {
            setMerging(null);
          }}
        />
      ) : conflictVersions !== null &&
        editing !== undefined &&
        preferences !== undefined &&
        conflictLayout === 'merge' ? (
        <ConflictView
          repoId={repoId}
          path={item.path}
          head={conflictVersions.head}
          incoming={conflictVersions.incoming}
          text={editing.text}
          version={editing.version}
          dirty={isDirty(editing)}
          saving={saving}
          resolveBlocker={resolving?.pending === true ? 'Another change is running.' : null}
          entry={entry}
          preferences={preferences}
          onChange={(text) => {
            buffers.edit(repoId, item.path, text);
          }}
          onSave={() => {
            void saveEdit();
          }}
          onResolve={saveAndResolve}
          onNavigateFile={onNavigateFile}
          onShowDiff={() => {
            setConflictLayout('diff');
          }}
          onOpenInEditor={openInEditor}
        />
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
          mode={hunks.data?.mode ?? null}
          lineEndings={bufferActive ? null : (hunks.data?.lineEndings ?? null)}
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
                    void saveEdit();
                  },
                  collapseHunks,
                  hunksCurrent,
                }
          }
          onOpenInEditor={openInEditor}
        />
      )}
    </div>
  );
}
