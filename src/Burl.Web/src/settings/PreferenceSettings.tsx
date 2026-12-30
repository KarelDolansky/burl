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
import { settingsButtonClass, SettingsGroup } from './fields';
import { checkboxSetting, numberSetting, selectSetting, textSetting } from './settingItems';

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
      <SettingsGroup
        title="Appearance"
        settings={[
          selectSetting({
            label: 'Theme',
            words: 'mode color colour',
            value: preferences.theme,
            options: themes,
            onChange: (theme) => {
              update({ theme });
            },
          }),
          selectSetting({
            label: 'Dark theme',
            words: 'mode color',
            value: preferences.darkTheme,
            options: darkThemes,
            hint: 'Graphite keeps every surface neutral grey; Slate tints the panels and bars blue-grey around the code.',
            onChange: (darkTheme) => {
              update({ darkTheme });
            },
          }),
          selectSetting({
            label: 'Contrast',
            words: 'color accessibility',
            value: preferences.contrast,
            options: contrasts,
            hint: 'High contrast has its own light and dark colours and accent.',
            onChange: (contrast) => {
              update({ contrast });
            },
          }),
          selectSetting({
            label: 'Accent colour',
            words: 'color',
            value: preferences.accentColor,
            options: accentColors,
            onChange: (accentColor) => {
              update({ accentColor });
            },
          }),
          selectSetting({
            label: 'Density',
            words: 'spacing height',
            value: preferences.density,
            options: densities,
            onChange: (density) => {
              update({ density });
            },
          }),
          numberSetting({
            label: 'Font size',
            words: 'text zoom scale',
            value: preferences.uiFontSize,
            min: 11,
            max: 18,
            step: 0.5,
            unit: 'px',
            onChange: (uiFontSize) => {
              update({ uiFontSize });
            },
          }),
          textSetting({
            label: 'Code font',
            words: 'family monospace',
            value: preferences.codeFont,
            placeholder: 'Built-in monospace fonts',
            hint: "A CSS font family, for example 'Fira Code'. Empty uses the built-in fonts.",
            onChange: (codeFont) => {
              update({ codeFont });
            },
          }),
          numberSetting({
            label: 'Code font size',
            words: 'text zoom',
            value: preferences.codeFontSize,
            min: 8,
            max: 32,
            step: 0.5,
            unit: 'px',
            onChange: (codeFontSize) => {
              update({ codeFontSize });
            },
          }),
        ]}
      />
      <SettingsGroup
        title="Diff viewer"
        settings={[
          selectSetting({
            label: 'Layout',
            words: 'split inline',
            value: preferences.diffLayout,
            options: layouts,
            onChange: (diffLayout) => {
              update({ diffLayout });
            },
          }),
          selectSetting({
            label: 'Changed lines',
            words: 'highlight words',
            value: preferences.highlight,
            options: highlights,
            onChange: (highlight) => {
              update({ highlight });
            },
          }),
          selectSetting({
            label: 'Whitespace',
            words: 'spaces tabs line endings',
            value: preferences.whitespace,
            options: whitespaces,
            onChange: (whitespace) => {
              update({ whitespace });
            },
          }),
          checkboxSetting({
            label: 'Collapse unchanged lines',
            words: 'fold hide',
            checked: preferences.collapseUnchanged,
            onChange: (collapseUnchanged) => {
              update({ collapseUnchanged });
            },
          }),
          numberSetting({
            label: 'Context lines',
            value: preferences.contextLines,
            min: 0,
            max: 100,
            onChange: (contextLines) => {
              update({ contextLines: Math.round(contextLines) });
            },
          }),
          checkboxSetting({
            label: 'Scroll both sides together',
            words: 'sync',
            checked: preferences.syncScroll,
            onChange: (syncScroll) => {
              update({ syncScroll });
            },
          }),
          checkboxSetting({
            label: 'Wrap long lines',
            words: 'word wrap',
            checked: preferences.wordWrap,
            onChange: (wordWrap) => {
              update({ wordWrap });
            },
          }),
          checkboxSetting({
            label: 'Syntax highlighting',
            words: 'color colour',
            checked: preferences.syntaxHighlighting,
            onChange: (syntaxHighlighting) => {
              update({ syntaxHighlighting });
            },
          }),
        ]}
      />
      <SettingsGroup
        title="Changes and annotate"
        settings={[
          selectSetting({
            label: 'Changed files',
            words: 'list folders',
            value: preferences.changeListLayout,
            options: listLayouts,
            onChange: (changeListLayout) => {
              update({ changeListLayout });
            },
          }),
          checkboxSetting({
            label: 'Annotate: author',
            words: 'blame',
            checked: preferences.annotateAuthor,
            onChange: (annotateAuthor) => {
              update({ annotateAuthor });
            },
          }),
          checkboxSetting({
            label: 'Annotate: date',
            words: 'blame time',
            checked: preferences.annotateDate,
            onChange: (annotateDate) => {
              update({ annotateDate });
            },
          }),
          checkboxSetting({
            label: 'Annotate: commit id',
            words: 'blame hash sha',
            checked: preferences.annotateCommit,
            onChange: (annotateCommit) => {
              update({ annotateCommit });
            },
          }),
        ]}
      />
      <SettingsGroup
        title="Remotes"
        settings={[
          checkboxSetting({
            label: 'Fetch in the background',
            words: 'automatic refresh',
            checked: preferences.fetchInBackground,
            hint: 'Fetches the open repositories every 10 minutes and shows the commits you can pull. It never asks for a password, and it skips repositories on servers and those you have not trusted.',
            onChange: (fetchInBackground) => {
              update({ fetchInBackground });
            },
          }),
        ]}
      />
      <SettingsGroup
        title="Updates"
        settings={[
          checkboxSetting({
            label: 'Check for updates automatically',
            checked: preferences.checkForUpdates,
            hint: 'Burl looks for a newer version when it starts and every 6 hours. It installs nothing without your click.',
            onChange: (checkForUpdates) => {
              update({ checkForUpdates });
            },
          }),
          {
            label: 'Check for updates',
            texts: ['Check for updates', 'version'],
            field: (
              <div>
                <CheckForUpdatesButton className={settingsButtonClass} />
              </div>
            ),
          },
        ]}
      />
    </>
  );
}
