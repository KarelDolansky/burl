import { useEffect, useMemo, useRef, useState } from 'react';
import type { Preferences } from '../api/settings';
import { swapSides } from '../diff/hunks';
import type { Direction } from '../diff/navigation';
import { navigationHint } from '../diff/navigationHint';
import { revertHunk } from '../diff/revert';
import { useCommand, useKeymap } from '../keyboard/useCommand';
import { ArrowDownIcon, ArrowUpIcon, ExternalIcon } from '../ui/icons';
import { ConflictVersions, parseConflicts, type ConflictSideName } from './conflictMarkers';
import {
  conflictAt,
  conflictFrom,
  mergeHunks,
  resolveConflict,
  withSideTaken,
  type ConflictChoice,
  type MergeHunk,
} from './conflicts';
import { MergePanes, type MergePanesHandle, type MergeSide } from './MergePanes';
import { useMergeHunks } from './useMergeHunks';

const buttonClass =
  'h-6 rounded-ui border border-border px-2 text-small hover:bg-hover disabled:text-muted disabled:hover:bg-transparent';
const iconButtonClass =
  'flex size-6 items-center justify-center rounded-ui text-muted hover:bg-hover hover:text-text';
const hintMs = 3000;
const uncertainReason =
  'Lines of this conflict look like its markers, so Burl cannot tell its sides apart. Edit it in the middle.';

/** One version of the conflicted file; `id` changes with the text. */
export interface ConflictVersion {
  text: string;
  id: string;
}

/** The indexes of the hunks that are conflicts, and the plain hunks, as the panes take them. */
function paneHunks(merged: readonly MergeHunk[]) {
  return {
    hunks: merged.map(({ hunk }) => hunk),
    conflicts: new Set(merged.flatMap(({ conflict }, index) => (conflict === null ? [] : [index]))),
  };
}

/**
 * Resolves the conflicts of a file (HEAD on the left, the working-tree file in the middle, the incoming version on the
 * right). The file keeps git's conflict markers until each conflict is replaced by one side, by both, or by an edit;
 * the arrows take a whole conflict or a clean change from one side. The middle is the file's edit buffer, so it is
 * saved like any other edit.
 */
export function ConflictView({
  repoId,
  path,
  head,
  incoming,
  text,
  version,
  dirty,
  saving,
  resolveBlocker,
  entry,
  preferences,
  onChange,
  onSave,
  onResolve,
  onNavigateFile,
  onShowDiff,
  onOpenInEditor,
}: {
  repoId: string;
  path: string;
  head: ConflictVersion;
  incoming: ConflictVersion;
  /** The working-tree file with the unsaved edits. */
  text: string;
  /** Counts edits of the text. */
  version: number;
  dirty: boolean;
  saving: boolean;
  /** Why the file cannot be marked as resolved now, apart from conflicts that are left; or null. */
  resolveBlocker: string | null;
  /** The conflict to start at: the last one when the file was reached backwards. */
  entry: 'first' | 'last' | null;
  preferences: Preferences;
  onChange: (text: string) => void;
  onSave: () => void;
  /** Saves the file and marks it as resolved. */
  onResolve: () => void;
  onNavigateFile: (direction: Direction) => boolean;
  /** Shows the file against HEAD instead. */
  onShowDiff: () => void;
  /** Absent when the file is not on this computer. */
  onOpenInEditor?: ((line: number) => void) | undefined;
}) {
  const keymap = useKeymap();
  const panes = useRef<MergePanesHandle>(null);
  const versions = useMemo(
    () => new ConflictVersions({ head: head.text, incoming: incoming.text }),
    [head.text, incoming.text],
  );
  const conflicts = useMemo(() => parseConflicts(text, versions), [text, versions]);
  const [initialLine] = useState(
    () => (entry === 'last' ? conflicts.at(-1) : conflicts[0])?.block.start ?? 1,
  );
  const [line, setLine] = useState(initialLine);
  const [hint, setHint] = useState<Direction | null>(null);
  const active = conflictAt(conflicts, line);
  const activeConflict = active === null ? undefined : conflicts[active];
  const { whitespace } = preferences;

  const sideTexts = (side: ConflictSideName, version: ConflictVersion) => () => ({
    oldContent: version.text,
    newContent: withSideTaken(text, conflicts, side, versions.texts),
  });
  const left = useMergeHunks(
    repoId,
    path,
    { name: 'head', identity: head.id },
    sideTexts('head', head),
    whitespace,
    version,
  );
  const right = useMergeHunks(
    repoId,
    path,
    { name: 'incoming', identity: incoming.id },
    sideTexts('incoming', incoming),
    whitespace,
    version,
  );
  const leftMerged = useMemo(() => mergeHunks(left.hunks, conflicts, 'head'), [left.hunks, conflicts]);
  const rightMerged = useMemo(() => mergeHunks(right.hunks, conflicts, 'incoming'), [right.hunks, conflicts]);
  const leftPane = useMemo(() => paneHunks(leftMerged), [leftMerged]);
  const rightPane = useMemo(
    () => paneHunks(rightMerged.map((merged) => ({ ...merged, hunk: swapSides(merged.hunk) }))),
    [rightMerged],
  );

  useEffect(() => {
    if (hint === null) {
      return;
    }
    const timer = setTimeout(() => {
      setHint(null);
    }, hintMs);
    return () => {
      clearTimeout(timer);
    };
  }, [hint]);

  const navigate = (direction: Direction) => {
    const next = conflictFrom(conflicts, line, direction);
    const conflict = next === null ? undefined : conflicts[next];
    if (conflict !== undefined) {
      setHint(null);
      panes.current?.goToLine(conflict.block.start);
    } else if (conflicts.length === 0 || hint === direction) {
      if (!onNavigateFile(direction)) {
        setHint(null);
      }
    } else {
      setHint(direction);
    }
  };
  useCommand('diff.nextChange', () => {
    navigate(1);
  });
  useCommand('diff.previousChange', () => {
    navigate(-1);
  });
  useCommand('file.save', onSave);
  useCommand(
    'diff.openInEditor',
    () => {
      onOpenInEditor?.(line);
    },
    onOpenInEditor !== undefined,
  );

  const take = (choice: ConflictChoice) => {
    if (activeConflict?.certain === true) {
      panes.current?.replace((result) => resolveConflict(result, activeConflict, choice, versions.texts));
    }
  };

  const side = (
    name: ConflictSideName,
    label: string,
    content: ConflictVersion,
    merged: readonly MergeHunk[],
    shown: ReturnType<typeof paneHunks>,
    current: boolean,
  ): MergeSide => {
    const owner = name === 'head' ? 'HEAD' : 'the incoming version';
    return {
      name,
      label,
      text: content.text,
      hunks: shown.hunks,
      conflicts: shown.conflicts,
      take: current
        ? {
            label: (index) => {
              const conflict = merged[index]?.conflict ?? null;
              return conflict === null
                ? `Take change ${String(index + 1)} from ${owner}`
                : `Resolve conflict ${String(conflict + 1)} with ${owner}`;
            },
            title: `Take these lines from ${owner} (Ctrl+Z undoes it)`,
            disabledReason: (index) => {
              const conflict = merged[index]?.conflict ?? null;
              return conflict === null || conflicts[conflict]?.certain !== false ? null : uncertainReason;
            },
            edit: (index, result, lineBreak) => {
              const hunk = merged[index];
              if (hunk === undefined) {
                return null;
              }
              if (hunk.conflict === null) {
                return revertHunk(hunk.hunk, content.text, result, lineBreak);
              }
              const conflict = conflicts[hunk.conflict];
              return conflict === undefined ? null : resolveConflict(result, conflict, name, versions.texts);
            },
          }
        : null,
    };
  };

  const error = left.error ?? right.error;
  const incomingLabel = conflicts.find((conflict) => conflict.incomingLabel !== '')?.incomingLabel;
  const [firstIncomingLabel] = useState(incomingLabel);
  const incomingName = incomingLabel ?? firstIncomingLabel;
  const actions: [ConflictChoice, string, string][] = [
    ['head', 'Take HEAD', "Replace the conflict with HEAD's lines"],
    ['incoming', 'Take incoming', 'Replace the conflict with the incoming lines'],
    ['both', 'Take both', "Replace the conflict with HEAD's lines followed by the incoming ones"],
  ];
  const blocker =
    conflicts.length > 0
      ? `${String(conflicts.length)} ${conflicts.length === 1 ? 'conflict is' : 'conflicts are'} left in the file.`
      : resolveBlocker;

  return (
    <div className="flex min-h-0 flex-1 flex-col" role="region" aria-label={`Conflicts of ${path}`}>
      <div className="flex shrink-0 flex-wrap items-center gap-x-2 gap-y-1 border-b border-border bg-panel-2 px-pad py-1">
        <span className="truncate font-semibold" title={path}>
          {dirty && (
            <span aria-label="Unsaved changes" title="Unsaved changes" className="mr-1 text-accent">
              ●
            </span>
          )}
          {path}
        </span>
        <button
          type="button"
          className={buttonClass}
          disabled={!dirty || saving}
          title={keymap.describe('Save', 'file.save')}
          onClick={onSave}
        >
          {saving ? 'Saving…' : 'Save'}
        </button>
        {actions.map(([choice, label, title]) => (
          <button
            key={choice}
            type="button"
            className={buttonClass}
            disabled={activeConflict?.certain !== true}
            title={activeConflict?.certain === false ? uncertainReason : title}
            onClick={() => {
              take(choice);
            }}
          >
            {label}
          </button>
        ))}
        <span className="flex-1" />
        <span className="font-mono text-small text-muted" aria-live="polite">
          {active === null
            ? 'No conflicts left'
            : `Conflict ${String(active + 1)} of ${String(conflicts.length)}`}
        </span>
        <button
          type="button"
          className={iconButtonClass}
          aria-label="Previous conflict"
          title={keymap.describe('Previous conflict', 'diff.previousChange')}
          onClick={() => {
            navigate(-1);
          }}
        >
          <ArrowUpIcon />
        </button>
        <button
          type="button"
          className={iconButtonClass}
          aria-label="Next conflict"
          title={keymap.describe('Next conflict', 'diff.nextChange')}
          onClick={() => {
            navigate(1);
          }}
        >
          <ArrowDownIcon />
        </button>
        {onOpenInEditor !== undefined && (
          <button
            type="button"
            className={iconButtonClass}
            aria-label="Open in external editor"
            title={keymap.describe('Open in external editor', 'diff.openInEditor')}
            onClick={() => {
              onOpenInEditor(line);
            }}
          >
            <ExternalIcon />
          </button>
        )}
        <button type="button" className={buttonClass} onClick={onShowDiff}>
          Diff with HEAD
        </button>
        <button
          type="button"
          className="h-6 rounded-ui bg-accent px-2 text-small text-accent-text disabled:opacity-50"
          disabled={blocker !== null}
          title={blocker ?? 'Stage the file as it is here'}
          onClick={onResolve}
        >
          {dirty ? 'Save and mark as resolved' : 'Mark as resolved'}
        </button>
      </div>
      {hint !== null && (
        <div role="status" className="border-b border-border bg-select px-pad py-0.5 text-small">
          {navigationHint('conflict', hint, keymap)}
        </div>
      )}
      {error !== null && (
        <div role="alert" className="border-b border-border bg-del-bg px-pad py-1 text-small">
          {error.message}
        </div>
      )}
      <MergePanes
        ref={panes}
        path={path}
        left={side('head', 'HEAD', head, leftMerged, leftPane, left.current)}
        right={side(
          'incoming',
          incomingName === undefined ? 'Incoming' : `Incoming: ${incomingName}`,
          incoming,
          rightMerged,
          rightPane,
          right.current,
        )}
        result={text}
        resultLabel="Working tree"
        initialLine={initialLine}
        preferences={preferences}
        onResultChange={onChange}
        onCursorLine={setLine}
      />
    </div>
  );
}
