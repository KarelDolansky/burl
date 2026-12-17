import { lazy, Suspense, useEffect, useRef, useState } from 'react';
import type { FileContent, Hunk } from '../api/repositories';
import { usePreferences } from '../app/usePreferences';
import { ContentNotice, ImageCompare } from './ContentNotice';
import { DiffToolbar } from './DiffToolbar';
import { EncodingPicker } from './EncodingPicker';
import { editorLine, navigationStep, type Direction } from './navigation';
import './diff.css';

const SideBySideDiff = lazy(() =>
  import('./SideBySideDiff').then((module) => ({ default: module.SideBySideDiff })),
);
const UnifiedDiff = lazy(() => import('./UnifiedDiff').then((module) => ({ default: module.UnifiedDiff })));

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
  /** Hunks of the file on disk, which keep the collapsed regions steady while typing. */
  collapseHunks: Hunk[];
  /** The shown hunks describe the current text, so they can be reverted one by one. */
  hunksCurrent: boolean;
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
}

const hintText: Record<Direction, string> = {
  1: 'Last change. Press F7 again for the next file.',
  [-1]: 'First change. Press Shift+F7 again for the previous file.',
};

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
}: DiffViewProps) {
  const { preferences, update } = usePreferences();
  const [state, setState] = useState<{ index: number | null; hint: Direction | null }>(() => ({
    index: entryIndex(entry, hunks.length),
    hint: null,
  }));
  const [reveal, setReveal] = useState<{ index: number } | null>(() => {
    const index = entryIndex(entry, hunks.length);
    return index === null ? null : { index };
  });
  const [shownFileKey, setShownFileKey] = useState(fileKey);
  const navigateRef = useRef<(direction: Direction) => void>(() => undefined);
  const openInEditorRef = useRef<(() => void) | undefined>(undefined);
  const saveRef = useRef<(() => void) | undefined>(undefined);

  if (fileKey !== shownFileKey) {
    setShownFileKey(fileKey);
    const index = entryIndex(entry, hunks.length);
    setState({ index, hint: null });
    setReveal(index === null ? null : { index });
  }

  const navigate = (direction: Direction) => {
    const step = navigationStep(state.index, hunks.length, direction, state.hint);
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
          onOpenInEditor(editorLine(hunks, state.index));
        };
  useEffect(() => {
    navigateRef.current = navigate;
    openInEditorRef.current = openInEditor;
    saveRef.current = editing?.onSave;
  });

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

  // F7 outside the editors (the editors handle it themselves while focused); F4 and Ctrl+S everywhere.
  useEffect(() => {
    const onKeyDown = (event: KeyboardEvent) => {
      if (
        (event.ctrlKey || event.metaKey) &&
        !event.altKey &&
        !event.shiftKey &&
        event.key.toLowerCase() === 's' &&
        saveRef.current !== undefined
      ) {
        event.preventDefault();
        saveRef.current();
        return;
      }
      if (event.defaultPrevented || event.ctrlKey || event.altKey || event.metaKey) {
        return;
      }
      if (event.key === 'F7') {
        event.preventDefault();
        navigateRef.current(event.shiftKey ? -1 : 1);
      } else if (event.key === 'F4' && !event.shiftKey && openInEditorRef.current !== undefined) {
        event.preventDefault();
        openInEditorRef.current();
      }
    };
    window.addEventListener('keydown', onKeyDown);
    return () => {
      window.removeEventListener('keydown', onKeyDown);
    };
  }, []);

  if (preferences === undefined) {
    return null;
  }

  const labels: [string, string] = [old?.label ?? 'Old', current?.label ?? 'New'];
  const detail = `${labels[0]} → ${labels[1]}${old !== null && current !== null && old.path !== current.path ? ` · renamed from ${old.path}` : ''}`;
  const images = old?.content.kind === 'Image' || current?.content.kind === 'Image';
  const text = !isBinary && isText(old) && isText(current);
  const editorProps = {
    path: current?.path ?? old?.path ?? title,
    oldPath: old?.path ?? current?.path ?? title,
    oldText: old?.content.text ?? '',
    newText: editing?.text ?? current?.content.text ?? '',
    hunks,
    preferences,
    reveal,
    onNavigate: navigate,
  };

  return (
    <div className="flex min-h-0 flex-1 flex-col">
      <DiffToolbar
        title={title}
        detail={detail}
        counter={{ current: state.index, total: hunks.length }}
        preferences={preferences}
        onPreferences={update}
        onNavigate={navigate}
        onOpenInEditor={openInEditor}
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
        encoding={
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
          {hintText[state.hint]}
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
            />
          )}
        </Suspense>
      )}
    </div>
  );
}
