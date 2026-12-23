import type { ReactNode } from 'react';
import type { IntralineHighlight, Preferences, WhitespaceMode } from '../api/settings';
import { Dropdown } from '../ui/Dropdown';
import { OptionsIcon } from '../ui/icons';
import { OptionRow } from './OptionRow';
import { highlightLabels, whitespaceLabels } from './diffLabels';

const contextChoices = [0, 2, 4, 8, 16];

const controlClass = 'h-6 min-w-0 flex-1 rounded-ui border border-border bg-bg px-1 text-small';

function Checkbox({
  label,
  checked,
  onChange,
}: {
  label: string;
  checked: boolean;
  onChange: (checked: boolean) => void;
}) {
  return (
    <label className="flex items-center gap-2 text-small">
      <input
        type="checkbox"
        className="accent-accent"
        checked={checked}
        onChange={(event) => {
          onChange(event.target.checked);
        }}
      />
      {label}
    </label>
  );
}

/** The menu of the diff viewer's less often changed options; each change applies and saves at once. */
export function DiffOptions({
  preferences,
  onPreferences,
  encoding,
}: {
  preferences: Preferences;
  onPreferences: (change: Partial<Preferences>) => void;
  /** The encoding picker; renders nothing for content without an encoding. */
  encoding: ReactNode;
}) {
  return (
    <Dropdown
      label="Diff options"
      title="Whitespace, highlighting, encoding and more"
      icon={<OptionsIcon />}
      align="right"
      active={preferences.whitespace !== 'None'}
    >
      {() => (
        <div className="flex flex-col gap-2">
          <OptionRow label="Whitespace">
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
          </OptionRow>
          <OptionRow label="Changed lines">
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
          </OptionRow>
          {encoding}
          <Checkbox
            label="Collapse unchanged lines"
            checked={preferences.collapseUnchanged}
            onChange={(collapseUnchanged) => {
              onPreferences({ collapseUnchanged });
            }}
          />
          {preferences.collapseUnchanged && (
            <OptionRow label="Keep">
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
            </OptionRow>
          )}
          {preferences.diffLayout === 'SideBySide' && (
            <Checkbox
              label="Scroll both sides together"
              checked={preferences.syncScroll}
              onChange={(syncScroll) => {
                onPreferences({ syncScroll });
              }}
            />
          )}
          <Checkbox
            label="Wrap long lines"
            checked={preferences.wordWrap}
            onChange={(wordWrap) => {
              onPreferences({ wordWrap });
            }}
          />
          <Checkbox
            label="Syntax highlighting"
            checked={preferences.syntaxHighlighting}
            onChange={(syntaxHighlighting) => {
              onPreferences({ syntaxHighlighting });
            }}
          />
        </div>
      )}
    </Dropdown>
  );
}
