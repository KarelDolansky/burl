import type { DiffLayout, Preferences } from '../api/settings';
import { ArrowDownIcon, ArrowUpIcon, ExternalIcon } from '../ui/icons';
import { DiffOptions } from './DiffOptions';
import { whitespaceLabels } from './diffLabels';
import { useKeymap } from '../keyboard/useCommand';
import { visibleText } from '../ui/visibleText';

function Segmented({ value, onChange }: { value: DiffLayout; onChange: (value: DiffLayout) => void }) {
  const options: [DiffLayout, string][] = [
    ['SideBySide', 'Side by side'],
    ['Unified', 'Unified'],
  ];
  return (
    <div
      role="radiogroup"
      aria-label="Layout"
      className="flex overflow-hidden rounded-ui border border-border"
    >
      {options.map(([option, label]) => (
        <button
          key={option}
          type="button"
          role="radio"
          aria-checked={value === option}
          className={`h-6 px-2 text-small ${value === option ? 'bg-select text-text' : 'text-muted hover:bg-hover'}`}
          onClick={() => {
            onChange(option);
          }}
        >
          {label}
        </button>
      ))}
    </div>
  );
}

export interface ChangeCounter {
  current: number | null;
  total: number;
  /** Something other than the shown lines changed. */
  changedOtherwise: boolean;
}

function counterText({ current, total, changedOtherwise }: ChangeCounter): string {
  if (total === 0) {
    return changedOtherwise ? 'No text changes' : 'No changes';
  }
  if (current === null) {
    return `${String(total)} ${total === 1 ? 'change' : 'changes'}`;
  }
  return `Change ${String(current + 1)} of ${String(total)}`;
}

export interface ToolbarEditing {
  dirty: boolean;
  saving: boolean;
  /** The unified layout shows the edit but does not take input. */
  inUnifiedLayout: boolean;
  onSave: () => void;
}

/** Path, change counter and navigation, the layout, and the menu with the other view options of the diff viewer (4.9). */
export function DiffToolbar({
  title,
  detail,
  counter,
  preferences,
  onPreferences,
  onNavigate,
  onOpenInEditor,
  editing,
  staging,
  changeNote,
  encodingNote,
  encodingPicker,
}: {
  title: string;
  detail: string;
  counter: ChangeCounter;
  preferences: Preferences;
  onPreferences: (change: Partial<Preferences>) => void;
  onNavigate: (direction: 1 | -1) => void;
  /** Absent when the file is not in the working tree. */
  onOpenInEditor: (() => void) | undefined;
  /** Present when the working-tree side can be edited. */
  editing?: ToolbarEditing | undefined;
  /** Present when changes can be staged or unstaged line by line. */
  staging?: { label: string; disabledReason: string | null; onApply: () => void } | undefined;
  /** Names changes that the lines do not show. */
  changeNote: React.ReactNode;
  /** Names an encoding other than plain UTF-8. */
  encodingNote: React.ReactNode;
  /** The encoding picker of the options menu. */
  encodingPicker: React.ReactNode;
}) {
  const keymap = useKeymap();
  const save = keymap.label('file.save');
  return (
    <div className="flex shrink-0 flex-wrap items-center gap-x-2 gap-y-1 border-b border-border bg-panel-2 px-pad py-1">
      <span className="truncate font-semibold" title={visibleText(title)}>
        {editing?.dirty === true && (
          <span aria-label="Unsaved changes" title="Unsaved changes" className="mr-1 text-accent">
            ●
          </span>
        )}
        {visibleText(title)}
      </span>
      <span className="text-small text-muted">{detail}</span>
      {editing !== undefined && (
        <span
          className="rounded-full border border-border bg-panel px-1.5 text-small text-muted"
          title={
            editing.inUnifiedLayout
              ? 'Switch to side by side to edit the working-tree file'
              : `The working-tree side can be edited${save === '' ? '' : `; ${save} saves`}`
          }
        >
          {editing.inUnifiedLayout ? 'Editable side by side' : 'Editable'}
        </span>
      )}
      {editing !== undefined && (
        <button
          type="button"
          disabled={!editing.dirty || editing.saving}
          className="h-6 rounded-ui border border-border px-2 text-small hover:bg-hover disabled:text-muted disabled:hover:bg-transparent"
          title={keymap.describe('Save', 'file.save')}
          onClick={editing.onSave}
        >
          {editing.saving ? 'Saving…' : 'Save'}
        </button>
      )}
      {staging !== undefined && (
        <button
          type="button"
          disabled={staging.disabledReason !== null}
          className="h-6 rounded-ui border border-border px-2 text-small hover:bg-hover disabled:text-muted disabled:hover:bg-transparent"
          title={staging.disabledReason ?? keymap.describe(staging.label, 'diff.stage')}
          onClick={staging.onApply}
        >
          {staging.label}
        </button>
      )}
      <span className="flex-1" />
      <span className="font-mono text-small text-muted" aria-live="polite">
        {counterText(counter)}
      </span>
      {changeNote}
      <button
        type="button"
        className="flex size-6 items-center justify-center rounded-ui text-muted hover:bg-hover hover:text-text"
        aria-label="Previous change"
        title={keymap.describe('Previous change', 'diff.previousChange')}
        onClick={() => {
          onNavigate(-1);
        }}
      >
        <ArrowUpIcon />
      </button>
      <button
        type="button"
        className="flex size-6 items-center justify-center rounded-ui text-muted hover:bg-hover hover:text-text"
        aria-label="Next change"
        title={keymap.describe('Next change', 'diff.nextChange')}
        onClick={() => {
          onNavigate(1);
        }}
      >
        <ArrowDownIcon />
      </button>
      {onOpenInEditor !== undefined && (
        <button
          type="button"
          className="flex size-6 items-center justify-center rounded-ui text-muted hover:bg-hover hover:text-text"
          aria-label="Open in external editor"
          title={keymap.describe('Open in external editor', 'diff.openInEditor')}
          onClick={onOpenInEditor}
        >
          <ExternalIcon />
        </button>
      )}
      {encodingNote}
      {preferences.whitespace !== 'None' && (
        <span
          className="rounded-full border border-border bg-panel px-1.5 text-small text-muted"
          title={`${whitespaceLabels[preferences.whitespace]}. Changes in whitespace may be hidden.`}
        >
          Whitespace ignored
        </span>
      )}
      <Segmented
        value={preferences.diffLayout}
        onChange={(diffLayout) => {
          onPreferences({ diffLayout });
        }}
      />
      <DiffOptions preferences={preferences} onPreferences={onPreferences} encoding={encodingPicker} />
    </div>
  );
}
