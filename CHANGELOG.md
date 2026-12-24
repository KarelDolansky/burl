# Changelog

All notable changes to Burl are listed here. The format follows [Conventional Commits](https://www.conventionalcommits.org/).

## [1.10.1] - 2026-12-24

### Bug fixes

- **history:** Name authors as the mailmap does, also in the author filter
- **repositories:** Open a repository again when its config changes or another one takes its place
- **editing:** Save files with names close to the length limit
- **writing:** Leave nothing half done when a checkout fails partway
- **submodules:** List the others when git cannot read one
- **conflicts:** Recognise markers made longer by conflict-marker-size

## [1.10.0] - 2026-12-24

### Features

- Offer core.checkStat minimal in a repository shared with another system
- **changes:** List the discarded changes to restore them later

### Bug fixes

- **diff:** Leave out unchanged files when comparing the working tree
- **history:** Squash and rename the right commit when others are dropped or become empty
- **discard:** Delete an untracked file whose removal is staged
- **storage:** Keep the settings when the power fails
- **git:** Report refused credentials, a held lock and a refused stash
- **diff:** Put reverted lines on a line of their own after a missing line break
- **reset:** Ignore files of which only the time changed
- **operations:** Keep message lines that start with # after a conflict
- **staging:** Keep files that a discard would remove without a copy
- **git:** Read submodule and blame paths with unusual characters
- **files:** Do not repeat commits in later pages of a file's history
- **web:** Keep the shared repository notice away after it was declined
- **remotes:** Say how to give a branch an upstream when a pull needs one
- **files:** Refuse links that lead into .git and keep private files private while saving
- **operations:** Say why a merge or rebase stopped without a conflict
- **remotes:** Leave FETCH_HEAD alone in a background fetch with git before 2.41
- **diff:** Keep both sides scrolling together after one side reached its end
- **staging:** Take back the right one of two equal lines at the end of a file

### Performance

- Start faster and use less memory
- **history:** Read the authors only for the user filter

### Refactoring

- Read the status once for all views

### Documentation

- **readme:** List difftool and --version in the usage

## [1.9.2] - 2026-12-23

### Bug fixes

- **web:** Stop reads that a newer change replaced
- **ssh:** Pause between polls of a slow server

### Documentation

- Explain how to share a repository between Windows and WSL

## [1.9.1] - 2026-12-23

### Bug fixes

- **git:** Wait until a finished git has released its directory

### Dependencies

- **deps:** Bump the npm group with 14 updates (#133)
- **deps:** Bump Scalar.AspNetCore from 3.5.2 to 3.6.0

## [1.9.0] - 2026-12-23

### Features

- **changes:** Resolve conflicts in a three-way merge view
- **history:** Squash, drop, reorder and rename the last commits

## [1.8.0] - 2026-12-23

### Features

- Clone and create repositories from the start page
- **cli:** Add burl difftool as the tool of git difftool
- **branches:** Recover lost commits from the reflog

## [1.7.0] - 2026-12-23

### Features

- **settings:** Add high contrast, accent colours, density and the UI font size
- **web:** Show an overview of the repository until something is selected
- **history:** Mark commits with the coloured initials of their author

### Bug fixes

- **web:** Run a change made during another one instead of losing it

### Documentation

- Refresh the screenshots

## [1.6.0] - 2026-12-23

### Features

- Cherry-pick, revert, reset and tag from the history
- Select several files to stage, discard or stash
- Start commit messages from the template or a recent message

### Bug fixes

- **git:** Show what is staged now on the index side of a diff
- **web:** Keep F7 on the changes when the cursor is on a repeated word

## [1.5.0] - 2026-12-23

### Features

- **web:** Move the less used diff options into one menu
- **web:** Mark changed lines with a solid bar and stronger dark colours
- Undo the last commit and keep its changes staged
- **web:** Switch branches from the status strip and open the settings from the title bar
- Fetch the open repositories in the background when it is turned on

## [1.4.2] - 2026-12-23

### Bug fixes

- **web:** Keep the cursor when a region folds after typing began
- **git:** Let a started write finish and stop a cancelled one cleanly
- Keep untouched bytes, exact file names and long path lists
- **host:** Survive damaged settings files and failed update checks
- **ssh:** Survive an unreachable server while watching and restoring tabs
- **git:** Read git's output whatever the user's configuration and commit dates are
- Recover from lost launches, aborted sign-in renewals and closed repositories
- **web:** Show changes made before the live updates started

## [1.4.1] - 2026-12-22

### Bug fixes

- **security:** Never run programs of an untrusted repository
- **web:** Keep writes, questions and drafts with their repository tab
- **web:** Keep the cursor, the edit and the window steady in the diff editor

## [1.4.0] - 2026-12-22

### Features

- **theme:** Add the slate dark theme

## [1.3.0] - 2026-12-22

### Features

- **diff:** Stage or unstage a change with a button on its ribbon

## [1.2.0] - 2026-12-22

### Features

- Run git on servers through the system ssh
- Open repositories on servers read-only over ssh
- Open commits, files, lines and issues on github
- **github:** Sign in with the device flow or the github cli
- **github:** Show the checks of commits and the titles of issues
- **github:** Show pull requests and the pull request of the current branch

### Bug fixes

- **files:** Read repository files without blocking git from deleting them

## [1.1.0] - 2026-12-22

### Features

- **core:** Add the write allowlist, trust for writes and staging of paths
- **core:** Discard changes with a backup for undo
- **web:** Stage, unstage and discard changes from the Changes view
- Commit and amend from the Changes view
- Stage and unstage single changes and selected lines
- Switch, create, rename and delete branches
- Fetch, pull and push with progress
- Stash, apply, pop and drop stashes
- Merge and rebase with conflict resolution

## [1.0.0] - 2026-12-21

### Documentation

- Mark the readme status as 1.0

## [0.6.0] - 2026-12-21

### Features

- **web:** Add Ctrl+P quick-open with fuzzy search in a web worker
- **web:** Add a command palette and go to a branch, tag or commit
- Add list keys, copy and context menus with open containing folder
- Add the settings page with code font, diff, editor and recent repositories

### Performance

- **web:** Preload the editor chunks when the app is idle
- **history:** Read five pages ahead so following pages skip git log

### Documentation

- Complete the readme with screenshots and a shortcut reference

## [0.5.0] - 2026-12-21

### Features

- **api:** Add stashes, worktrees, submodules and compare endpoints
- **web:** Add branches, stashes and compare views
- **cli:** Open burl diff a..b and a...b in the compare view

## [0.4.1] - 2026-12-21

### Bug fixes

- **core:** Never look into submodule work trees

## [0.4.0] - 2026-12-21

### Features

- **core:** List trees per directory and stream incremental blame
- **api:** Add file and line history endpoints
- **web:** Add files view with tree, preview and file history
- **web:** Annotate files with age colours and previous-revision steps
- Show the history of selected lines with the diff of the range
- **cli:** Add burl blame and burl log -L

## [0.3.0] - 2026-12-17

### Features

- **core:** Lay out the commit graph for history pages
- **web:** Add the history view with the commit graph and commit detail
- **host:** Count ahead/behind for chosen branches and keep favourite branches
- **web:** Add the branch tree and the history filter bar
- Add keyboard shortcuts with a registry and a settings page
- **cli:** Add burl log and burl show
- **web:** Show the diffs of a commit's files in the history view

### Bug fixes

- **core:** Report a stopped git run as cancelled when its reads end normally
- **web:** Save preference changes in order so the last one wins
- **web:** Update shortcut handlers when React commits

## [0.2.1] - 2026-12-17

### Features

- Filter the history and add commit detail, authors and upstream tracking

### Bug fixes

- **web:** Keep code readable on changed lines in both themes

## [0.2.0] - 2026-12-17

### Features

- **host:** Restore the window size, position and maximised state
- Restore the tabs of the last session
- **web:** Group repository tabs

## [0.1.2] - 2026-12-17

### Bug fixes

- **host:** Open the window without a console on Windows through burlw.exe
- **web:** Make the text selection and diff colours stand out
- **web:** Keep following the file on disk when an edit only joined its line breaks

## [0.1.1] - 2026-12-17

### Documentation

- The AppImage needs fuse3, not the FUSE 2 library

## [0.1.0] - 2026-12-17

### Features

- **core:** Add read-only git runner with allowlist and version check
- **core:** Parse porcelain v2 status
- **core:** Read objects through long-lived cat-file processes
- **web:** Add the design tokens, Monaco theme and app icon
- **core:** Neutralise commands from untrusted repository config
- **core:** Read file versions and compute diff hunks
- **host:** Serve repositories over the local API
- **web:** Add the application shell with repository tabs, start page and change list
- **web:** Add the diff viewer with ribbons, synchronised scrolling and change navigation
- Report repository changes live over server-sent events
- **host:** Forward later launches to the running instance
- Open files in the external editor
- Burl diff with staged, revision and path targets
- **cli:** Shell completion for zsh, bash and PowerShell
- **web:** Trust prompt and restricted-mode banner
- Encoding indicator and picker in the diff toolbar
- **web:** Directory tree layout for the change list
- Compare a changed file with a branch, tag or revision
- **api:** Save edited working-tree files and diff unsaved buffers
- **web:** Edit the working-tree side of the diff and save it
- **web:** Revert a change with its ribbon arrow
- Merge an unsaved edit with a newer file on disk per change
- Ask about unsaved edits before the window closes
- App icon for the window, executable and installers
- Install hooks, desktop integration and update checks with Velopack

### Bug fixes

- **host:** Own the log file per app, embed the frontend on windows, explain missing linux libraries
- **core:** Wait for the whole git process tree after stopping it
- **core:** Find children a git launcher starts while it is being stopped
- **core:** Read gitlinks, long Windows paths and other section 6 repository shapes
- **web:** Collapsing never moves the viewport; no line backgrounds without highlighting
- **core:** Wait for exiting git children after stopping a command on Windows
- **test:** Stop two CI flakes in the blob speed-up and E2E clean-up

