import { lazy, Suspense, useEffect, useState } from 'react';
import type { FileContent, Hunk } from '../api/repositories';
import { usePreferences } from '../app/usePreferences';
import type { Keymap } from '../keyboard/keymap';
import { useCommand, useKeymap } from '../keyboard/useCommand';
import { ContentNotice, ImageCompare } from './ContentNotice';
import { DiffToolbar } from './DiffToolbar';
import { EncodingNote, EncodingPicker } from './EncodingPicker';
import { isEmptySelection, stagingSymbol, wholeHunk, type LineSelection } from './lineSelection';
import { editorLine, navigationStep, shownIndex, type Direction } from './navigation';
import type { HunkStaging } from './SideBySideDiff';
import './diff.css';
import { editorViews } from '../app/editorViews';

const SideBySideDiff = lazy(() =>
  editorViews.sideBySideDiff().then((module) => ({ default: module.SideBySideDiff })),
);
const UnifiedDiff = lazy(() => editorViews.unifiedDiff().then((module) => ({ default: module.UnifiedDiff })));

export interface DiffSideContent {
  path: string;
  label: string;
  content: FileContent;
}

/** An edit of the working-tree side (plan 4.9 Editing). */
export interface DiffEditing {
  /** The buffer's text, shown on the new side. */
  text: string;
  dirty: boolean;
  saving: boolean;
  onChange: (text: string) => void;
  onSave: () => void;
  /** Hunks that keep the collapsed regions steady while typing; null while they are not known. */
  collapseHunks: Hunk[] | null;
  /** The shown hunks describe the current text, so they can be reverted one by one. */
  hunksCurrent: boolean;
}

/** Staging or unstaging single changes or selected lines of the shown diff. */
export interface DiffStaging {
  verb: 'Stage' | 'Unstage';
  /** Why lines cannot be staged now, or null. */
  disabledReason: string | null;
  onApply: (selection: LineSelection) => void;
}

export interface DiffViewProps {
  /** Changes when another file is shown; navigation state resets. */
  fileKey: string;
  title: string;
  old: DiffSideContent | null;
  current: DiffSideContent | null;
  hunks: Hunk[];
  isBinary: boolean;
  /** Reveal the first or last change when the file opens (after F7 / Shift+F7 from the previous file). */
  entry: 'first' | 'last' | null;
  /** Show the next or previous file; returns false when there is none. */
  onNavigateFile: (direction: Direction) => boolean;
  onLoadFull: () => void;
  /** The encoding the user picked for this file, or null when it is detected. */
  pickedEncoding: string | null;
  /** Decodes both sides with an encoding, or detects it again for null. */
  onPickEncoding: (encoding: string | null) => void;
  /** Opens the file at a new-side line; absent when the file is not in the working tree. */
  onOpenInEditor?: ((line: number) => void) | undefined;
  /** Present when the new side is the working-tree file and can be edited. */
  editing?: DiffEditing | undefined;
  /** Present when the shown changes can be staged or unstaged line by line. */
  staging?: DiffStaging | undefined;
}

function hintText(direction: Direction, keymap: Keymap): string {
  const [edge, command, file] =
    direction === 1
      ? (['Last', 'diff.nextChange', 'next'] as const)
      : (['First', 'diff.previousChange', 'previous'] as const);
  const key = keymap.label(command);
  return `${edge} change. ${key === '' ? 'Go on' : `Press ${key} again`} for the ${file} file.`;
}

function entryIndex(entry: 'first' | 'last' | null, total: number): number | null {
  if (entry === null || total === 0) {
    return null;
  }
  return entry === 'first' ? 0 : total - 1;
}

function isText(side: DiffSideContent | null): boolean {
  return side === null || side.content.kind === 'Text' || side.content.kind === 'Missing';
}

/** The diff viewer (4.9): toolbar, then the side-by-side or unified editors, or a notice for non-text content. */
export function DiffView({
  fileKey,
  title,
  old,
  current,
  hunks,
  isBinary,
  entry,
  onNavigateFile,
  onLoadFull,
  pickedEncoding,
  onPickEncoding,
  onOpenInEditor,
  editing,
  staging,
}: DiffViewProps) {
  const { preferences, update } = usePreferences();
  const keymap = useKeymap();
  const [state, setState] = useState<{ index: number | null; hint: Direction | null }>(() => ({
    index: entryIndex(entry, hunks.length),
    hint: null,
  }));
  const [reveal, setReveal] = useState<{ index: number } | null>(() => {
    const index = entryIndex(entry, hunks.length);
    return index === null ? null : { index };
  });
  const [shownFileKey, setShownFileKey] = useState(fileKey);
  const [selectedLines, setSelectedLines] = useState<LineSelection | null>(null);

  if (fileKey !== shownFileKey) {
    setShownFileKey(fileKey);
    setSelectedLines(null);
    const first = entryIndex(entry, hunks.length);
    setState({ index: first, hint: null });
    setReveal(first === null ? null : { index: first });
  }

  // The hunks change under the position: staging the last one leaves fewer.
  const index = shownIndex(state.index, hunks.length);
  const navigate = (direction: Direction) => {
    const step = navigationStep(index, hunks.length, direction, state.hint);
    if (step.kind === 'change') {
      setState({ index: step.index, hint: null });
      setReveal({ index: step.index });
    } else if (step.kind === 'hint') {
      setState({ ...state, hint: direction });
    } else if (!onNavigateFile(direction)) {
      setState({ ...state, hint: null });
    }
  };
  const openInEditor =
    onOpenInEditor === undefined
      ? undefined
      : () => {
          onOpenInEditor(editorLine(hunks, index));
        };
  useCommand('diff.nextChange', () => {
    navigate(1);
  });
  useCommand('diff.previousChange', () => {
    navigate(-1);
  });
  useCommand(
    'diff.openInEditor',
    () => {
      openInEditor?.();
    },
    openInEditor !== undefined,
  );
  const currentHunk = index === null ? undefined : hunks[index];
  const stageTarget =
    staging === undefined
      ? null
      : selectedLines !== null && !isEmptySelection(selectedLines)
        ? { label: `${staging.verb} selected lines`, selection: selectedLines }
        : currentHunk !== undefined
          ? { label: `${staging.verb} this change`, selection: wholeHunk(currentHunk) }
          : null;
  const applyStaging = () => {
    if (staging !== undefined && stageTarget !== null && staging.disabledReason === null) {
      staging.onApply(stageTarget.selection);
      setSelectedLines(null);
    }
  };
  useCommand('diff.stage', applyStaging, staging !== undefined);
  const hunkStaging: HunkStaging | undefined =
    staging === undefined
      ? undefined
      : {
          verb: staging.verb,
          disabledReason: staging.disabledReason,
          onApply: (index) => {
            const hunk = hunks[index];
            if (hunk !== undefined && staging.disabledReason === null) {
              staging.onApply(wholeHunk(hunk));
              setSelectedLines(null);
            }
          },
        };
  useCommand(
    'file.save',
    () => {
      editing?.onSave();
    },
    editing !== undefined,
  );

  useEffect(() => {
    if (state.hint === null) {
      return;
    }
    const timer = setTimeout(() => {
      setState((previous) => ({ ...previous, hint: null }));
    }, 3000);
    return () => {
      clearTimeout(timer);
    };
  }, [state.hint]);

  if (preferences === undefined) {
    return null;
  }

  const labels: [string, string] = [old?.label ?? 'Old', current?.label ?? 'New'];
  const detail = `${labels[0]} → ${labels[1]}${old !== null && current !== null && old.path !== current.path ? ` · renamed from ${old.path}` : ''}`;
  const images = old?.content.kind === 'Image' || current?.content.kind === 'Image';
  const text = !isBinary && isText(old) && isText(current);
  const editorProps = {
    fileKey,
    path: current?.path ?? old?.path ?? title,
    oldPath: old?.path ?? current?.path ?? title,
    oldText: old?.content.text ?? '',
    newText: editing?.text ?? current?.content.text ?? '',
    hunks,
    preferences,
    reveal,
    ...(staging === undefined ? {} : { onSelectLines: setSelectedLines }),
  };

  return (
    <div className="flex min-h-0 flex-1 flex-col">
      <DiffToolbar
        title={title}
        detail={detail}
        counter={{ current: index, total: hunks.length }}
        preferences={preferences}
        onPreferences={update}
        onNavigate={navigate}
        onOpenInEditor={openInEditor}
        staging={
          staging === undefined
            ? undefined
            : {
                label: stageTarget?.label ?? `${staging.verb} this change`,
                disabledReason:
                  staging.disabledReason ??
                  (stageTarget === null
                    ? preferences.diffLayout === 'Unified'
                      ? 'Go to a change (F7) or select changed lines first.'
                      : `Use the ${stagingSymbol(staging.verb)} beside a change, go to a change (F7) or select changed lines first.`
                    : null),
                onApply: applyStaging,
              }
        }
        editing={
          editing === undefined
            ? undefined
            : {
                dirty: editing.dirty,
                saving: editing.saving,
                inUnifiedLayout: preferences.diffLayout === 'Unified',
                onSave: editing.onSave,
              }
        }
        encodingNote={<EncodingNote old={old?.content ?? null} current={current?.content ?? null} />}
        encodingPicker={
          <EncodingPicker
            old={old?.content ?? null}
            current={current?.content ?? null}
            picked={pickedEncoding}
            onPick={onPickEncoding}
          />
        }
      />
      {state.hint !== null && (
        <div role="status" className="border-b border-border bg-select px-pad py-0.5 text-small">
          {hintText(state.hint, keymap)}
        </div>
      )}
      {images ? (
        <ImageCompare old={old?.content ?? null} current={current?.content ?? null} labels={labels} />
      ) : !text ? (
        <ContentNotice
          old={old?.content ?? null}
          current={current?.content ?? null}
          labels={labels}
          onLoadFull={onLoadFull}
        />
      ) : (
        <Suspense
          fallback={<div className="flex flex-1 items-center justify-center bg-bg text-muted">Loading…</div>}
        >
          {preferences.diffLayout === 'Unified' ? (
            <UnifiedDiff {...editorProps} />
          ) : (
            <SideBySideDiff
              {...editorProps}
              editable={editing !== undefined}
              {...(editing === undefined
                ? {}
                : {
                    onChange: editing.onChange,
                    collapseHunks: editing.collapseHunks,
                    revertable: editing.hunksCurrent,
                  })}
              {...(hunkStaging === undefined ? {} : { hunkStaging })}
            />
          )}
        </Suspense>
      )}
    </div>
  );
}
