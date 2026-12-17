# Changelog

All notable changes to Burl are listed here. The format follows [Conventional Commits](https://www.conventionalcommits.org/).

## [0.2.1] - 2026-12-17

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

