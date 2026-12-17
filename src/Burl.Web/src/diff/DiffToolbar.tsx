import type { DiffLayout, IntralineHighlight, Preferences, WhitespaceMode } from '../api/settings';
import { ArrowDownIcon, ArrowUpIcon, ExternalIcon } from '../ui/icons';
import { useKeymap } from '../keyboard/useCommand';

const highlightLabels: Record<IntralineHighlight, string> = {
  Words: 'Highlight words',
  Characters: 'Highlight characters',
  Lines: 'Highlight lines',
  None: 'No highlighting',
};

const whitespaceLabels: Record<WhitespaceMode, string> = {
  None: 'Do not ignore whitespace',
  IgnoreAtLineEnd: 'Ignore trailing whitespace',
  IgnoreAll: 'Ignore all whitespace',
  IgnoreAllAndBlankLines: 'Ignore whitespace and blank lines',
};

const contextChoices = [0, 2, 4, 8, 16];

const controlClass = 'h-6 rounded-ui border border-border bg-bg px-1 text-small';

function Toggle({
  label,
  pressed,
  onChange,
}: {
  label: string;
  pressed: boolean;
  onChange: (value: boolean) => void;
}) {
  return (
    <button
      type="button"
      aria-pressed={pressed}
      className={`h-6 rounded-ui border px-2 text-small ${pressed ? 'border-accent bg-select text-text' : 'border-border text-muted hover:bg-hover'}`}
      onClick={() => {
        onChange(!pressed);
      }}
    >
      {label}
    </button>
  );
}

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
}

function counterText({ current, total }: ChangeCounter): string {
  if (total === 0) {
    return 'No changes';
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

/** Path, change counter and navigation, and the view modes of the diff viewer (4.9). */
export function DiffToolbar({
  title,
  detail,
  counter,
  preferences,
  onPreferences,
  onNavigate,
  onOpenInEditor,
  editing,
  encoding,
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
  /** The encoding indicator and picker. */
  encoding: React.ReactNode;
}) {
  const keymap = useKeymap();
  const save = keymap.label('file.save');
  return (
    <div className="flex shrink-0 flex-wrap items-center gap-x-2 gap-y-1 border-b border-border bg-panel-2 px-pad py-1">
      <span className="truncate font-semibold" title={title}>
        {editing?.dirty === true && (
          <span aria-label="Unsaved changes" title="Unsaved changes" className="mr-1 text-accent">
            ●
          </span>
        )}
        {title}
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
      <span className="flex-1" />
      <span className="font-mono text-small text-muted" aria-live="polite">
        {counterText(counter)}
      </span>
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
      {encoding}
      <Segmented
        value={preferences.diffLayout}
        onChange={(diffLayout) => {
          onPreferences({ diffLayout });
        }}
      />
      <select
        aria-label="Intra-line highlighting"
        className={controlClass}
        value={preferences.highlight}
        onChange={(event) => {
          onPreferences({ highlight: event.target.value as IntralineHighlight });
        }}
      >
        {Object.entries(highlightLabels).map(([value, label]) => (
          <option key={value} value={value}>
            {label}
          </option>
        ))}
      </select>
      <select
        aria-label="Whitespace"
        className={controlClass}
        value={preferences.whitespace}
        onChange={(event) => {
          onPreferences({ whitespace: event.target.value as WhitespaceMode });
        }}
      >
        {Object.entries(whitespaceLabels).map(([value, label]) => (
          <option key={value} value={value}>
            {label}
          </option>
        ))}
      </select>
      <Toggle
        label="Collapse unchanged"
        pressed={preferences.collapseUnchanged}
        onChange={(collapseUnchanged) => {
          onPreferences({ collapseUnchanged });
        }}
      />
      {preferences.collapseUnchanged && (
        <select
          aria-label="Context lines"
          className={controlClass}
          value={preferences.contextLines}
          onChange={(event) => {
            onPreferences({ contextLines: Number(event.target.value) });
          }}
        >
          {[...new Set([...contextChoices, preferences.contextLines])]
            .sort((a, b) => a - b)
            .map((lines) => (
              <option key={lines} value={lines}>
                {lines} context {lines === 1 ? 'line' : 'lines'}
              </option>
            ))}
        </select>
      )}
      {preferences.diffLayout === 'SideBySide' && (
        <Toggle
          label="Sync scroll"
          pressed={preferences.syncScroll}
          onChange={(syncScroll) => {
            onPreferences({ syncScroll });
          }}
        />
      )}
      <Toggle
        label="Wrap"
        pressed={preferences.wordWrap}
        onChange={(wordWrap) => {
          onPreferences({ wordWrap });
        }}
      />
      <Toggle
        label="Syntax"
        pressed={preferences.syntaxHighlighting}
        onChange={(syntaxHighlighting) => {
          onPreferences({ syntaxHighlighting });
        }}
      />
    </div>
  );
}
