import type {
  AccentColor,
  ChangeListLayout,
  ContrastPreference,
  DarkTheme,
  Density,
  DiffLayout,
  IntralineHighlight,
  ThemePreference,
  WhitespaceMode,
} from '../api/settings';
import { usePreferences } from '../app/usePreferences';
import { highlightLabels, whitespaceLabels } from '../diff/diffLabels';
import { CheckForUpdatesButton } from '../shell/CheckForUpdatesButton';
import {
  CheckboxField,
  NumberField,
  SelectField,
  settingsButtonClass,
  SettingsSection,
  TextField,
} from './fields';

function options<T extends string>(labels: Record<T, string>): { value: T; label: string }[] {
  return (Object.entries(labels) as [T, string][]).map(([value, label]) => ({ value, label }));
}

const themes = options<ThemePreference>({ System: 'Follow the system', Light: 'Light', Dark: 'Dark' });
const darkThemes = options<DarkTheme>({ Graphite: 'Graphite', Slate: 'Slate' });
const contrasts = options<ContrastPreference>({
  System: 'Follow the system',
  Standard: 'Standard',
  High: 'High',
});
const accentColors = options<AccentColor>({
  Blue: 'Blue',
  Teal: 'Teal',
  Green: 'Green',
  Violet: 'Violet',
  Orange: 'Orange',
  Pink: 'Pink',
});
const densities = options<Density>({ Compact: 'Compact', Comfortable: 'Comfortable' });
const layouts = options<DiffLayout>({ SideBySide: 'Side by side', Unified: 'Unified' });
const highlights = options<IntralineHighlight>(highlightLabels);
const whitespaces = options<WhitespaceMode>(whitespaceLabels);
const listLayouts = options<ChangeListLayout>({ Flat: 'Flat list', Tree: 'Directory tree' });

/** Appearance, diff viewer, changes, annotate, remote and update preferences; each change applies and saves at once. */
export function PreferenceSettings() {
  const { preferences, update } = usePreferences();
  if (preferences === undefined) {
    return null;
  }
  return (
    <>
      <SettingsSection title="Appearance">
        <SelectField
          label="Theme"
          value={preferences.theme}
          options={themes}
          onChange={(theme) => {
            update({ theme });
          }}
        />
        <SelectField
          label="Dark theme"
          value={preferences.darkTheme}
          options={darkThemes}
          hint="Graphite keeps every surface neutral grey; Slate tints the panels and bars blue-grey around the code."
          onChange={(darkTheme) => {
            update({ darkTheme });
          }}
        />
        <SelectField
          label="Contrast"
          value={preferences.contrast}
          options={contrasts}
          hint="High contrast has its own light and dark colours and accent."
          onChange={(contrast) => {
            update({ contrast });
          }}
        />
        <SelectField
          label="Accent colour"
          value={preferences.accentColor}
          options={accentColors}
          onChange={(accentColor) => {
            update({ accentColor });
          }}
        />
        <SelectField
          label="Density"
          value={preferences.density}
          options={densities}
          onChange={(density) => {
            update({ density });
          }}
        />
        <NumberField
          label="Font size"
          value={preferences.uiFontSize}
          min={11}
          max={18}
          step={0.5}
          unit="px"
          onChange={(uiFontSize) => {
            update({ uiFontSize });
          }}
        />
        <TextField
          label="Code font"
          value={preferences.codeFont}
          placeholder="Built-in monospace fonts"
          hint="A CSS font family, for example 'Fira Code'. Empty uses the built-in fonts."
          onChange={(codeFont) => {
            update({ codeFont });
          }}
        />
        <NumberField
          label="Code font size"
          value={preferences.codeFontSize}
          min={8}
          max={32}
          step={0.5}
          unit="px"
          onChange={(codeFontSize) => {
            update({ codeFontSize });
          }}
        />
      </SettingsSection>
      <SettingsSection title="Diff viewer">
        <SelectField
          label="Layout"
          value={preferences.diffLayout}
          options={layouts}
          onChange={(diffLayout) => {
            update({ diffLayout });
          }}
        />
        <SelectField
          label="Changed lines"
          value={preferences.highlight}
          options={highlights}
          onChange={(highlight) => {
            update({ highlight });
          }}
        />
        <SelectField
          label="Whitespace"
          value={preferences.whitespace}
          options={whitespaces}
          onChange={(whitespace) => {
            update({ whitespace });
          }}
        />
        <CheckboxField
          label="Collapse unchanged lines"
          checked={preferences.collapseUnchanged}
          onChange={(collapseUnchanged) => {
            update({ collapseUnchanged });
          }}
        />
        <NumberField
          label="Context lines"
          value={preferences.contextLines}
          min={0}
          max={100}
          onChange={(contextLines) => {
            update({ contextLines: Math.round(contextLines) });
          }}
        />
        <CheckboxField
          label="Scroll both sides together"
          checked={preferences.syncScroll}
          onChange={(syncScroll) => {
            update({ syncScroll });
          }}
        />
        <CheckboxField
          label="Wrap long lines"
          checked={preferences.wordWrap}
          onChange={(wordWrap) => {
            update({ wordWrap });
          }}
        />
        <CheckboxField
          label="Syntax highlighting"
          checked={preferences.syntaxHighlighting}
          onChange={(syntaxHighlighting) => {
            update({ syntaxHighlighting });
          }}
        />
      </SettingsSection>
      <SettingsSection title="Changes and annotate">
        <SelectField
          label="Changed files"
          value={preferences.changeListLayout}
          options={listLayouts}
          onChange={(changeListLayout) => {
            update({ changeListLayout });
          }}
        />
        <CheckboxField
          label="Annotate: author"
          checked={preferences.annotateAuthor}
          onChange={(annotateAuthor) => {
            update({ annotateAuthor });
          }}
        />
        <CheckboxField
          label="Annotate: date"
          checked={preferences.annotateDate}
          onChange={(annotateDate) => {
            update({ annotateDate });
          }}
        />
        <CheckboxField
          label="Annotate: commit id"
          checked={preferences.annotateCommit}
          onChange={(annotateCommit) => {
            update({ annotateCommit });
          }}
        />
      </SettingsSection>
      <SettingsSection title="Remotes">
        <CheckboxField
          label="Fetch in the background"
          checked={preferences.fetchInBackground}
          hint="Fetches the open repositories every 10 minutes and shows the commits you can pull. It never asks for a password, and it skips repositories on servers and those you have not trusted."
          onChange={(fetchInBackground) => {
            update({ fetchInBackground });
          }}
        />
      </SettingsSection>
      <SettingsSection title="Updates">
        <CheckboxField
          label="Check for updates automatically"
          checked={preferences.checkForUpdates}
          hint="Burl looks for a newer version when it starts and every 6 hours. It installs nothing without your click."
          onChange={(checkForUpdates) => {
            update({ checkForUpdates });
          }}
        />
        <div>
          <CheckForUpdatesButton className={settingsButtonClass} />
        </div>
      </SettingsSection>
    </>
  );
}
