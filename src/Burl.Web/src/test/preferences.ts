import type { Preferences } from '../api/settings';

/** What the host sends for a settings file without choices. */
export const defaultPreferences: Preferences = {
  theme: 'System',
  darkTheme: 'Graphite',
  contrast: 'System',
  accentColor: 'Blue',
  density: 'Compact',
  uiFontSize: 12.5,
  codeFont: '',
  codeFontSize: 12.5,
  diffLayout: 'SideBySide',
  highlight: 'Words',
  whitespace: 'None',
  collapseUnchanged: true,
  contextLines: 4,
  syncScroll: true,
  wordWrap: false,
  syntaxHighlighting: true,
  changeListLayout: 'Flat',
  annotateAuthor: true,
  annotateDate: true,
  annotateCommit: false,
  fetchInBackground: false,
  checkForUpdates: true,
  rememberMonitor: false,
};
