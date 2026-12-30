import type { Chord } from './chords';

/**
 * Where a command's shortcut works: `global` anywhere in the window while the command is available, `fileList` in a
 * focused file list, `list` in any focused list, `changeList` in the focused list of the Changes view,
 * `commitMessage` in the commit message box.
 */
export type CommandScope = 'global' | 'fileList' | 'list' | 'changeList' | 'commitMessage';

export interface CommandDefinition {
  /** Stable id, stored with the user's changes. */
  id: string;
  title: string;
  category: string;
  /** Default combinations; the first is shown in tooltips. */
  keys: readonly Chord[];
  scope: CommandScope;
}

const global = (id: string, category: string, title: string, keys: readonly Chord[]): CommandDefinition => ({
  id,
  category,
  title,
  keys,
  scope: 'global',
});

const tabNumbers = [1, 2, 3, 4, 5, 6, 7, 8] as const;

/** Every command with a keyboard shortcut, in the order the settings list them. */
export const commands: readonly CommandDefinition[] = [
  global('tab.next', 'Tabs', 'Next tab', ['Ctrl+Tab', 'Ctrl+PageDown']),
  global('tab.previous', 'Tabs', 'Previous tab', ['Ctrl+Shift+Tab', 'Ctrl+PageUp']),
  ...tabNumbers.map((n) =>
    global(`tab.goTo${String(n)}`, 'Tabs', `Go to tab ${String(n)}`, [`Alt+${String(n)}`]),
  ),
  global('tab.goToLast', 'Tabs', 'Go to the last tab', ['Alt+9']),
  global('tab.moveLeft', 'Tabs', 'Move tab left', ['Ctrl+Shift+PageUp']),
  global('tab.moveRight', 'Tabs', 'Move tab right', ['Ctrl+Shift+PageDown']),
  global('tab.close', 'Tabs', 'Close tab', ['Ctrl+W']),
  global('tab.reopenClosed', 'Tabs', 'Reopen closed tab', ['Ctrl+Shift+T']),
  global('repository.open', 'Repository', 'Open a repository…', ['Ctrl+O']),
  global('repository.clone', 'Repository', 'Clone a repository…', []),
  global('repository.create', 'Repository', 'Create a repository…', []),
  global('repository.repair', 'Repository', 'Check and repair the repository…', []),
  global('view.changes', 'Views', 'Changes', ['Ctrl+1']),
  global('view.history', 'Views', 'History', ['Ctrl+2']),
  global('view.files', 'Views', 'Files', ['Ctrl+3']),
  global('view.branches', 'Views', 'Branches', ['Ctrl+4']),
  global('view.stashes', 'Views', 'Stashes', ['Ctrl+5']),
  global('view.compare', 'Views', 'Compare', ['Ctrl+6']),
  global('view.pullRequests', 'Views', 'Pull requests', ['Ctrl+7']),
  global('view.refresh', 'Views', 'Refresh', ['F5']),
  global('remote.fetch', 'Remote', 'Fetch from all remotes', []),
  global('remote.pull', 'Remote', 'Pull into the current branch', []),
  global('remote.push', 'Remote', 'Push the current branch', []),
  global('branch.switch', 'Branches', 'Switch to a branch…', ['Ctrl+B']),
  global('branch.recover', 'Branches', 'Recover lost commits…', []),
  global('stash.push', 'Stashes', 'Stash the changes…', []),
  global('file.quickOpen', 'Files', 'Go to file…', ['Ctrl+P']),
  global('history.goTo', 'History', 'Go to a branch, tag or commit…', []),
  global('file.selectionHistory', 'Files', 'Show history for selection', ['Alt+H']),
  global('navigation.back', 'Navigation', 'Back', ['Alt+Left']),
  global('navigation.forward', 'Navigation', 'Forward', ['Alt+Right']),
  global('diff.nextChange', 'Diff', 'Next change', ['F7']),
  global('diff.previousChange', 'Diff', 'Previous change', ['Shift+F7']),
  global('diff.openInEditor', 'Diff', 'Open in the external editor', ['F4']),
  global('file.save', 'Diff', 'Save the edited file', ['Ctrl+S']),
  global('diff.stage', 'Diff', 'Stage or unstage the selected lines or the current change', ['Alt+S']),
  {
    id: 'fileList.openDiff',
    category: 'File lists',
    title: 'Show the diff of the selected file',
    keys: ['Ctrl+D'],
    scope: 'fileList',
  },
  {
    id: 'changes.toggleStage',
    category: 'Changes',
    title: 'Stage or unstage the selected file',
    keys: ['Space'],
    scope: 'changeList',
  },
  {
    id: 'changes.discard',
    category: 'Changes',
    title: 'Discard the changes of the selected file…',
    keys: ['Delete'],
    scope: 'changeList',
  },
  {
    id: 'changes.commit',
    category: 'Changes',
    title: 'Commit the staged changes',
    keys: ['Ctrl+Enter'],
    scope: 'commitMessage',
  },
  global('changes.undoCommit', 'Changes', 'Undo the last commit', []),
  global('changes.restoreDiscarded', 'Changes', 'Restore discarded changes…', []),
  {
    id: 'list.copy',
    category: 'Lists',
    title: 'Copy the commit id, name or path of the selected item',
    keys: ['Ctrl+C'],
    scope: 'list',
  },
  global('app.commandPalette', 'Application', 'Commands…', ['Ctrl+K', 'Ctrl+Shift+P']),
  global('app.settings', 'Application', 'Settings', ['Ctrl+,']),
  global('app.gitSettings', 'Application', 'Git settings', []),
  global('app.checkForUpdates', 'Application', 'Check for updates', []),
];

export type CommandId = string;
