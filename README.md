# Burl

**Burl** is a fast Git repository viewer for Windows and Linux. Open any folder and immediately see what matters:
working changes, diffs, history with a graph, branches, blame and file history.

> A _burl_ is a knot in wood where branches grow together.

> **Status:** 1.0. Updates arrive automatically; nothing is installed without your click.

![Changes view with the side-by-side diff](docs/images/changes.png)

## Features

- **Changes view:** staged, unstaged, untracked and conflicted files as a flat list or a directory tree, refreshed
  live when anything changes the repository. Stage and unstage files (`Space`), several files at once (`Shift` or
  `Ctrl` with a click, `Shift+↑` / `Shift+↓`), whole groups, single changes (the `+` / `−` beside a change in the
  side-by-side diff) or selected lines (`Alt+S` in the diff). Discard changes (`Delete`) with undo; **Discarded…** restores those of the
  last 7 days, and what an aborted merge or rebase, a skipped commit or one side of a conflict replaced.
- **Commit** or amend (`Ctrl+Enter`) with the repository's hooks. The message starts from `commit.template` or a recent
  one. Undo the last commit while its changes stay staged.
- **Clone or create** a repository on the start page: from a URL or a folder, with git's progress and Cancel, or make a
  folder an empty repository.
- **Fetch, pull and push** from the status strip with git's progress, your credential helpers and SSH agent. Burl fetches
  the open repositories in the background if you turn it on in the settings. Pull merges or rebases only when your
  config or your choice says so, the first push of a branch shows where it goes and which commits it sends, and a forced
  push only replaces what the last fetch saw.
- **Diff viewer:** side by side with connecting ribbons or unified, change navigation (`F7`), whitespace and highlight
  modes, collapsed unchanged lines, word wrap, syntax highlighting, encoding picker, comparison with any revision.
- **Editing in the diff:** edit the working-tree side, revert a change with its arrow, save with `Ctrl+S`, merge
  your edit with a newer version on disk; Burl asks before unsaved edits would be lost.
- **Command line:** `burl .`, `burl diff` with staged, revision and path targets, `burl diff a..b` and `a...b` for
  the Compare view, `burl log` and `burl show` for the history, `burl blame` and `burl log -L` for a file's lines,
  shell completion, a single running instance. `burl difftool` shows the files of `git difftool` (see below).
- **Overview:** until you select a file or commit, Burl shows where the branch stands against its upstream, the last
  commits, the branches with the newest commits and the stashes.
- **History:** the commits of all refs with a graph and coloured initials of their authors, commit detail with its files, a branch tree with favourites and
  ahead/behind, filters by branch, author, date, path and text. From a commit: cherry-pick or revert it, reset the branch to it
  (Burl asks first when that takes pushed commits off the branch), tag it, or start a branch there. **Edit commits from
  here…** squashes, drops, reorders and renames the last commits of the branch in one step.
- **Branches:** local and remote branches and tags with their last commit, worktrees and submodules; a worktree or
  submodule opens in a new tab. Click the branch in the status strip (`Ctrl+B`) to switch to another one. Switch, create (from any branch, tag or commit in History), rename and delete
  branches, or check out a commit without a branch; Burl asks before a switch leaves commits that are on no branch. Merge a branch or commit into the current branch or rebase onto
  it; a banner shows the merge or rebase in progress with Continue, Skip and Abort, and conflicts are resolved in a
  three-way merge view (HEAD, the file, the incoming version) or with one side's version of the whole file. **Stashes** with their staged, unstaged and untracked changes; stash all changes or those of the
  selected files, apply, pop or drop a stash. **Lost commits** after a reset, an amended commit, a rebase or a deleted
  branch are listed from git's reflog and brought back with a new branch.
- **Repair** after a power failure: when `HEAD`, the index or objects are damaged, Burl shows what it can restore from your
  files, the index and the reflog, and does it when you agree. Only content with the right checksum is restored, your
  files stay as they are, and the damaged ones are kept for 30 days. **Check and repair the repository…** in the
  command palette looks for damage at any time.
- **Compare:** any two branches, tags or revisions, from their merge base (`a...b`) or directly (`a..b`), with the
  files and commits of the range.
- **Files:** go to any tracked file with `Ctrl+P`, the tree at any revision with a syntax-highlighted preview, the
  file's history across renames, annotate (blame) with age colours and "Annotate previous revision", and the history
  of selected lines (`Alt+H`).
- **Repositories on servers:** open `host:/path` or `ssh://host/path` (host may be an alias from `~/.ssh/config`)
  and browse it read-only through the system `ssh`, with your keys, agent and config; Burl never asks for a
  password. Changes, history, branches, files and annotate work as for a local repository and refresh every few
  seconds. Save repositories on the start page; their servers are offered for the next location.
- **GitHub:** open a commit, a file at a line or an issue reference (`#123`) on github.com when a remote points
  there. Signed in, History shows the checks of each commit (✓ ✗ ●, opening the run), an issue reference shows the
  issue's title and state, the status strip shows the current branch's pull request, and the Pull requests view lists
  the open ones with their reviews and checks and shows their changes in the Compare view. Sign in under Settings with a code entered on github.com, or let Burl use the sign-in of
  the GitHub CLI (`gh`); the token stays in the Windows Credential Manager or the system keyring.
- **External editor:** open the file at the change (`F4`); file context menus also copy the path and open the
  containing folder.
- **Lists:** move with the arrows or J/K, copy a commit id, branch name or path with `Ctrl+C`.
- **Tabs:** drag a tab to another place, into a group or out of it, and a group by its label; the next start opens the
  tabs, groups and their order again. The middle mouse button closes a tab.
- **Keyboard shortcuts:** a command palette (`Ctrl+K` or `Ctrl+Shift+P`) with every command and its shortcut, tabs
  (`Ctrl+Tab`, `Ctrl+W`, `Ctrl+Shift+T`, `Alt+1`…`9`), views, refresh and back/forward; every shortcut can be changed
  in Settings (`Ctrl+,`).
- **Settings:** theme (light, dark in Graphite or Slate, or the system's), high contrast, accent colour, density and font
  size of the UI, code font and size, diff viewer defaults,
  annotate columns, the external editor with a test, recent repositories, update checks. One search finds all of them,
  the shortcuts and the settings of git. The window comes back to its
  monitor, size and position; on Wayland turn on **Remember the monitor** for that.
- **Git settings:** name and e-mail, signing, pull and push, conflicts, line endings and protection against power failures,
  for all your repositories or for one, with the file that each value comes from. Everything else in your git config is
  shown, without what looks like a password or a token. Burl changes only what you save, keeps the earlier file for 30 days
  and can undo the change. Open **Git settings** from Settings, the command palette or the menu of a tab. When git does not
  know who you are, a commit asks for your name and e-mail.
- **Untrusted repositories** open restricted until you trust them.

<table>
  <tr>
    <td><img src="docs/images/history.png" alt="History with the graph and the detail of a merge commit"></td>
    <td><img src="docs/images/compare.png" alt="Compare view of a tag and a branch from their merge base"></td>
  </tr>
  <tr>
    <td align="center">History with the graph</td>
    <td align="center">Compare from the merge base</td>
  </tr>
  <tr>
    <td><img src="docs/images/annotate.png" alt="Annotate view of a file with the author and date of each line"></td>
    <td><img src="docs/images/unified-dark.png" alt="Unified diff in the dark theme"></td>
  </tr>
  <tr>
    <td align="center">Annotate</td>
    <td align="center">Unified diff, dark theme</td>
  </tr>
  <tr>
    <td><img src="docs/images/overview.png" alt="Overview with the last commits, the recent branches and a stash"></td>
    <td><img src="docs/images/high-contrast.png" alt="Diff in the dark high-contrast theme"></td>
  </tr>
  <tr>
    <td align="center">Overview of the repository</td>
    <td align="center">High contrast</td>
  </tr>
</table>

Burl changes a repository only when you ask it to: staging, committing, branches, merging and rebasing, stashes,
syncing with remotes, changing a git setting and saving a file you edit in the diff viewer. Repositories whose hooks or settings could
make git run programs are changed only after you trust them.

## Install

### Windows 10/11 (x64)

1. Download `Burl-win-Setup.exe` from the [latest release](https://github.com/KarelDolansky/burl/releases/latest)
   and run it. It installs for the current user into `%LOCALAPPDATA%\Burl`, without administrator rights.
2. The installer is not code-signed, so Microsoft Defender SmartScreen may show "Windows protected your PC".
   Choose **More info → Run anyway**.

The installer adds `burl` to your user `PATH` (open a new terminal) and "Open in Burl" to the folder context menu,
and creates a Start menu shortcut. In a terminal, `burl …` opens the window and returns the prompt at once. Uninstall it from **Settings → Apps → Installed apps**; that removes the `PATH`
entry and the context menu as well.

### Linux (x64): Debian 13, Ubuntu 24.04, Fedora

Burl ships as a single `Burl.AppImage` that updates itself in place. It needs glibc 2.38 or newer, so Debian 12
and Ubuntu 22.04 are not supported.

1. Install the runtime packages:
   - Debian/Ubuntu: `sudo apt install libwebkit2gtk-4.1-0 libnotify4 fuse3`
   - Fedora: `sudo dnf install webkit2gtk4.1 libnotify fuse3`
2. Download `Burl.AppImage` from the [latest release](https://github.com/KarelDolansky/burl/releases/latest) into a
   directory you own (for example `~/Applications`), so that updates can replace it, and make it executable:
   `chmod +x ~/Applications/Burl.AppImage`.
3. Integrate it with the desktop: `~/Applications/Burl.AppImage --integrate`. This creates the `~/.local/bin/burl`
   link (`~/.local/bin` must be on `PATH`), a menu entry with the icon and "Open in Burl" for folders in Nautilus
   (Scripts menu) and Dolphin. `burl --unintegrate` removes all of it; then delete the AppImage.

### Burl as `git difftool`

```sh
git config --global diff.tool burl
git config --global difftool.burl.cmd 'burl difftool "$LOCAL" "$REMOTE" "$MERGED"'
```

`git difftool` then opens each changed file in its own Burl window and goes on when you close it.

### Updates

The installed version is shown in Settings and on the start page. Burl checks this repository's releases at
startup and every 6 hours. When a newer version exists, a bar offers **Restart to update**; Burl downloads it
only after that click and starts the new version. **Check for updates** in Settings, on the start page or in the
command palette looks at once, and offers again a version you put off with **Later**. Turn the automatic check off in
Settings.

## Goals

- **Instant:** `burl .` from a terminal opens a usable window within a second.
- **A first-class diff viewer:** side by side with connecting ribbons, change navigation and whitespace modes,
  built on the Monaco editor and showing exactly the hunks `git diff` shows.
- **Live:** edit a file in any editor and the change list and the open diff refresh on their own.
- **Safe:** reading never modifies the repository; changes run only as actions you choose, each as one fixed git
  command. Opening or changing a repository never runs commands or hooks defined in that repository unless you trust
  it. Where git would overwrite an ignored file (a `.env` that was tracked once) or throw away changes that it was told
  not to look at, both without a word, Burl refuses and names the file. It also starts no change that git would leave
  half done because another program has a file open or the disk does not take the name of a file.
- **Fast on large repositories:** hundreds of thousands of commits and 100k+ files.

## No telemetry

Burl collects nothing. It sends network requests only to check for updates against this repository's GitHub Releases
and, when you are signed in to GitHub, to read github.com for your repositories there. Setting `Burl__GitHub__Enabled`
to `false` turns all GitHub access off.

## Requirements

- git 2.30 or newer, on `PATH` or, on Windows, where Git for Windows installs it
- **Windows 10/11 (x64):** WebView2 runtime (preinstalled)
- **Linux (x64):** glibc 2.38 or newer, WebKitGTK 4.1, libnotify and FUSE (`fusermount3`, see [Install](#linux-x64-debian-13-ubuntu-2404-fedora))

## Usage

```sh
burl [<path>]            # open the repository containing <path> (default: the current directory)
burl diff                # Changes view of the repository in the current directory
burl diff --staged       # ... with the first staged change selected (also --cached)
burl diff <rev>          # the working tree compared with any git revision (HEAD~2, main, @{u}, a tag)
burl diff [...] -- <path>...  # any of the above, limited to paths relative to the current directory
burl diff <a>..<b>       # Compare view: the files of <a> against those of <b> (an empty side is HEAD)
burl diff <a>...<b>      # Compare view: what <b> changed since it forked from <a>
burl log                 # History view starting at HEAD
burl log <rev-range>     # ... starting at revisions, ^exclusions and ranges (main..topic, v1.0...HEAD)
burl log [...] -- <path>...   # ... limited to paths, also ones deleted since
burl show [<rev>]        # one commit in the History view (default: HEAD)
burl log -L <start>,<end>:<file> [<rev>]  # the commits that changed the lines, as git log -L (also <start>,+<count>)
burl blame <file>[:<line>]  # the file of HEAD with the commit of each line, scrolled to the line
burl <path> <command>    # any of the above in another directory, as git -C
burl --browser           # open in the default browser instead of a window
burl --port 5180         # listen on a fixed port
burl difftool <old> <new> [<name>]  # two files in a window of their own, as git difftool (see above)
burl completion <shell>  # print the completion script for zsh, bash or powershell
burl --help
burl --version
```

Revisions and paths are validated with git before anything opens; invalid input prints an error and exits with 1.
In PowerShell, keep a space after `-L`: `-L3,5:file` without it is a PowerShell syntax error.
When Burl is already running, a later `burl …` opens the target in the running window and returns at once.

### One repository in Windows and in WSL

Git on Windows and git in WSL see different inodes, owners and change times of the same files. After one of them has
written the index, the other one reads every file again, which is slow in a large repository and slowest in WSL under
`/mnt`. Burl notices such a repository and offers the setting that ends it. You can also set it yourself, once in the
repository, on either side:

```sh
git config core.checkStat minimal
```

Set it in the repository, not only for one of the two: git can miss a change when they compare files by different rules.

### Shell completion

Completion covers commands, options, branches, tags and remote branches for revisions (also after `^` and in
`a..b` / `a...b` ranges), and files for paths.
It is opt-in; Burl never edits shell configuration files.

- **zsh** (oh-my-zsh, plain zsh or another framework): write the script to a directory on `fpath`, then restart the shell.
  With oh-my-zsh:

  ```sh
  mkdir -p "${ZSH_CUSTOM:-$HOME/.oh-my-zsh/custom}/plugins/burl"
  burl completion zsh > "${ZSH_CUSTOM:-$HOME/.oh-my-zsh/custom}/plugins/burl/_burl"
  ```

  and add `burl` to `plugins=(...)` in `~/.zshrc`. Plain zsh: `burl completion zsh > <dir>/_burl`
  for any `<dir>` listed in `fpath` before `compinit` runs.

- **bash**: add `eval "$(burl completion bash)"` to `~/.bashrc`.
- **PowerShell**: add `burl completion powershell | Out-String | Invoke-Expression` to `$PROFILE`.

### Aliases

Burl installs no aliases. These short names fit next to the oh-my-zsh `git` plugin aliases without clashing:

```sh
alias gv='burl .'
alias gvd='burl diff'
alias gvl='burl log'
```

The window talks to a local server that listens only on `127.0.0.1` and requires a random per-session token.

## Keyboard shortcuts

| Keys                         | Command                                                                                                 |
| ---------------------------- | ------------------------------------------------------------------------------------------------------- |
| `Ctrl+K`, `Ctrl+Shift+P`     | Command palette: every command with its shortcut                                                        |
| `Ctrl+P`                     | Go to file                                                                                              |
| `Ctrl+1` … `Ctrl+7`          | Changes, History, Files, Branches, Stashes, Compare, Pull requests; again: back to the list of the view |
| `F7`, `Shift+F7`             | Next and previous change, continuing in the next file                                                   |
| `F4`                         | Open the file at the change in the external editor                                                      |
| `Ctrl+S`                     | Save the edited file                                                                                    |
| `Ctrl+D`                     | Show the diff of the selected file                                                                      |
| `Space`, `Delete`            | Stage or unstage, discard the changes of the selected files                                             |
| `Shift+↑`, `Shift+↓`         | Select several files in the Changes view                                                                |
| `Ctrl+Enter`                 | Commit (in the commit message box)                                                                      |
| `Alt+S`                      | Stage or unstage the selected lines or the current change                                               |
| `Ctrl+C`                     | Copy the commit id, name or path of the selected item                                                   |
| `Alt+H`                      | History of the selected lines                                                                           |
| `Alt+Left`, `Alt+Right`      | Back and forward                                                                                        |
| `F5`                         | Refresh                                                                                                 |
| `Ctrl+O`                     | Open a repository                                                                                       |
| `Ctrl+Tab`, `Ctrl+Shift+Tab` | Next and previous tab (also `Ctrl+PageDown`, `Ctrl+PageUp`; with `Shift` too, these move the tab)       |
| `Alt+1` … `Alt+8`, `Alt+9`   | Go to a tab, go to the last tab                                                                         |
| `Ctrl+W`, `Ctrl+Shift+T`     | Close a tab, reopen a closed tab                                                                        |
| `Ctrl+,`                     | Settings                                                                                                |

Lists move with the arrows, `J`/`K`, `PageUp`/`PageDown`, `Home` and `End`; Right and Left open and close a folder; the
context menu key or `Shift+F10` opens an item's menu. Every shortcut can be changed in Settings.

## Building from source

See [CONTRIBUTING.md](CONTRIBUTING.md).

## Stack

.NET 10 (ASP.NET Core Minimal API, Photino.NET window), React 19 + TypeScript + Vite + Tailwind CSS,
git via its command line interface. Architecture decisions: [docs/decisions.md](docs/decisions.md).

## License

[MIT](LICENSE)
