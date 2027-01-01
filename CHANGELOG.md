# Changelog

All notable changes to Burl are listed here. The format follows [Conventional Commits](https://www.conventionalcommits.org/).

## [1.18.0] - 2027-01-01

### Features

- **ui:** Make the branch, the number of changes and the conflicts stand out in the bar of a repository, and mark Pull and Push when they have commits to move
- **ui:** Give the groups of every list the same readable heading with a count
- **history:** Start each commit with its subject and show its branches and tags after it
- **branches:** Line up the columns of all branches and tags, mark the current branch and list the newest tags first
- **overview:** Say how many files changed next to what there is to push and pull

## [1.17.0] - 2026-12-31

### Features

- **tabs:** Move tabs and groups by dragging them, also into a group and out of it, or with `Ctrl+Shift+PageUp` and `Ctrl+Shift+PageDown`; the order stays after a restart
- **settings:** Search all settings in one field, also the keyboard shortcuts by their keys, and go on to the settings of git with the same search
- **settings:** Put the cursor in the search field when the settings open
- **tabs:** Close a tab with a click of the middle mouse button
- **commit:** Keep the commit message being written, and the choice to amend, over a restart and when the tab is closed
- **push:** Show what the first push of a branch sends before it does: the branch and the address it goes to, also when git pushes to another address than it fetches from, the commits that the remote does not have, and whether tags go along

### Bug fixes

- **push:** Push nothing when the branch has moved since the dialog showed what would be sent, and show it again
- **repair:** Show what else is damaged after `HEAD` was repaired again in an open repository, instead of closing the dialog
- **ui:** Keep dialogs inside the window: a long remote address ran out of the push dialog, and a high dialog out of a low window
- **tabs:** Keep the groups of the tabs, and the view of each, when the page is loaded again
- **tabs:** Lose none of the quick keys that open closed tabs again, also while a tab is still closing
- **staging:** Keep the staged content of a file that was deleted since: unstaging it, or staging another file in its place, dropped the only copy, also of a file outside of a sparse checkout
- **operations:** Refuse a cherry-pick or revert that would change files with local changes, and with older git also a stash and the rest of several commits: before 2.34 git replaces such a file when its folder was renamed
- **operations:** Refuse a merge when a new file with local changes, also ones that `git update-index` hides, has the name of a folder on the other side; git gave the merge up and threw away hidden changes
- **operations:** Put changes that `git update-index --assume-unchanged` hides back when git gives up a merge, for whatever reason, and resets them
- **operations:** Keep the stash of a merge or rebase that began on the command line with `autoStash` when it is aborted or finished and git does not bring back a version that was only staged
- **operations:** Refuse to abort or skip while only the index has the content of a file that was deleted after it was staged, also when `git update-index` hides that, and say how to get it back
- **operations:** Do not say that files were not written when git only finds a folder in place of a file that it deletes
- **stash:** Apply nothing of a stash that git would refuse because of local changes; its new files stayed behind and blocked the next try, also with a folder in place of a file that was taken out of the index
- **stash:** Refuse to restore the staged part of a stash when a folder is in place of one of its files, instead of applying the rest and saying that git refused
- **stash:** Refuse a stash whose own files are in place of each other before anything is applied, and say how to get them out of it
- **stash:** Refuse to restore the staged part of a stash next to a folder of the same name, where git before 2.98 leaves an index that it cannot commit
- **stash:** Report a stash as applied also when one of its changes was staged already and git ends with an error because of another file
- **stash:** Report conflicts as conflicts, and a stash as applied, also when git ends with another error because a file was taken out of the index

## [1.16.0] - 2026-12-30

### Features

- **settings:** Show the settings of git, for all repositories or for one, with the file that each comes from
- **settings:** Change about twenty of them, such as name and e-mail, signing, pull and push, line endings and `core.fsync`, with Undo
- **commit:** Ask for the name and e-mail when git does not know them

### Bug fixes

- **repositories:** Let a pull, commit or other write end properly when its repository is closed or opened again meanwhile
- **pull:** Look at the settings of git again after the transfer, because another program may have changed them
- **remotes:** Leave out the password also in URLs of other kinds than HTTP

## [1.15.0] - 2026-12-30

### Features

- **updates:** Check for updates at any time: Check for updates in Settings, on the start page and in the command palette

### Bug fixes

- **stash:** Refuse a merge, rebase or pull that would bring binary files in changes that git puts aside (`autoStash`) back with other line endings, and keep the changes in a stash when it happens all the same
- **stash:** Notice also a renamed file that git damages when it applies a stash, and keep a stash that git did not write completely
- **updates:** End a check for updates that gets no answer after 30 seconds
- **updates:** Restart to update also while Burl looks for a newer version, instead of refusing it after edits were discarded
- **files:** Keep a file in place at any moment while it is saved on Windows, so no other program finds it missing
- **files:** Say why a file cannot be saved on Windows: another program has it open, or the user may not change it
- **files:** Never bring back a file that another program deletes while it is saved on Windows

## [1.14.0] - 2026-12-29

### Features

- **repair:** Repair a repository that a power failure has damaged: `HEAD`, the index, files, folders and commits
- **repair:** Check a repository for damage at any time: Check and repair the repository… in the command palette

### Bug fixes

- **git:** Notice an index that is cut off although git still reads it
- **git:** Notice an object with a few bytes too many or too few, and read objects whose names are in upper case

## [1.13.0] - 2026-12-28

### Features

- **settings:** Show the installed version in Settings and on the start page
- **window:** Bring the window back to its monitor on Wayland too: Settings → Window → Remember the monitor

### Bug fixes

- **window:** Open a maximised window on the monitor it was moved to, not on the one where it was maximised
- **window:** Keep the size of the window when its monitor is gone, and on Wayland with monitors of different sizes
- **window:** Fit the first window to a small screen
- **window:** Open the window although the settings or the saved state cannot be read

## [1.12.0] - 2026-12-28

### Features

- **branches:** Ask before a switch leaves commits that are on no branch and offer to keep them on a new one
- **push:** Show the commits that a forced push would delete from the remote
- **stashes:** Show stashes that git no longer lists and add them to the list again
- **stashes:** Ask before a stash loses what a filter leaves out, such as the results of a notebook
- **changes:** Say why a discarded file stays in the list of changes
- **trust:** Know the harmless settings of git 2.98

### Bug fixes

- **git:** Refuse a write that would overwrite or delete ignored, hidden, staged or nested work, and name the paths
- **git:** Find files that another program holds, names that are too long and a full disk before anything is changed
- **git:** Change only the branch, commit and operation that the user saw, also when a terminal moves them meanwhile
- **git:** Wait until no other program writes the index before a write or a save
- **git:** Write commits, refs and copies to the disk before a write ends
- **git:** Do not write in repositories that a power failure has damaged, and say how to repair them
- **git:** Offer changes back that an interrupted merge, rebase, discard or abort put aside
- **git:** Refuse branch and tag names that differ only in letter case where file names ignore it
- **git:** Download missing contents of partial clones and Git LFS before the write that needs them
- **stashes:** Refuse files that git could not bring back: binary files taken for text, encodings, attributes in the same stash and names that differ only in letter case
- **stashes:** Keep a stash in the list when its staged part or line feeds of a binary file did not come back
- **stashes:** Keep what is staged when git before 2.98 cannot restore the staged part of a stash
- **branches:** Keep staged files where the other commit has a folder in their place, or a file in place of their folder
- **staging:** Say when git stages something else than the folder has
- **staging:** Leave out files that are one file on this disk, links that would lead nowhere and new names that differ only in letter case
- **staging:** Keep files executable when they are staged on Windows
- **clone:** Name files that are the same on this file system
- **operations:** Keep messages and squashed commits of a rebase with the commits they belong to
- **operations:** Finish a stopped rebase of merges with older git
- **operations:** Keep copies of what skip, abort and taking one side of a conflict replace
- **remotes:** Never move or delete local branches and tags with a fetch
- **remotes:** Keep the history of a shallow clone when its first commit is amended and pushed by force
- **remotes:** Force a push right after a clone also with git before 2.98
- **editing:** Never bring the version of another branch back when a save meets a switch
- **editing:** Tell lines that look like conflict markers from git's own
- **changes:** Discard a link together with what it leads to
- **changes:** Show a file as changed that the undo of a discard has just brought back on Windows
- **blame:** Show the annotation when a list of ignored commits cannot be read
- **ssh:** Do not replace waiting connections that nobody used
- Leave the user on their page when a slow action ends

### Performance

- **remotes:** Pull with one connection
- **git:** Write the trees of large commits and stashes at once
- **git:** Create, rename and delete branches and tags without waiting for programs that use the index
- **diff:** Show and edit files with very many changes without waiting

## [1.11.0] - 2026-12-25

### Features

- **diff:** Name changed file modes and line endings
- **security:** Allow the page only Burl's own content and no frames
- Bring a view back as it was left and open folders of the change list only on purpose

### Bug fixes

- Keep the lines between panes visible on a scaled display
- Wait for another git process that holds the index before a write
- Leave no partial copies behind when the disk is full
- Keep the keyboard focus in the view and text readable on selected rows
- **ssh:** Recover from a lost connection and wait for fewer round trips
- Leave the user on their page when restored tabs arrive late
- Keep the other settings when one value cannot be read
- Keep the line endings of untouched lines when a file is saved
- Resolve conflicts of files that one side deleted
- Continue cherry-picks and reverts of several commits and name conflicts of stashed changes
- Keep the history visible and the tabs saved with hundreds of paths
- **cli:** Forward every launch to the running instance and in half the time
- **windows:** Discard read-only files and files with reserved names
- **git:** End unused object readers so other programs can delete packs
- Keep a finished comparison when its temporary files cannot be deleted
- **api:** Report a repository closed during a read as closed
- **windows:** Open a drive from the context menu
- **windows:** Save a file that another program holds for a moment
- **github:** Keep pull requests and checks current and count all of them
- **updates:** Start the updater only after running writes have ended
- **trust:** Do not ask about settings of merge and diff tools
- **operations:** Keep git's comments out of messages with any comment character and cleanup
- **remotes:** Limit the time without progress instead of the whole transfer
- **diff:** Place changes and annotations right in files with a carriage return inside a line
- **branches:** Rename a branch that only changes its letter case on Windows
- **stashes:** Keep a merge in progress and apply nothing when an untracked file is in the way
- **changes:** Delete a file that is only marked for adding when it is discarded
- **history:** Name dates in the future instead of calling them now
- **ui:** Show hidden characters in names and keep long names and many labels out of the way
- **changes:** Keep the staged deletion of a file that is discarded after marking it for adding
- **launch:** Name a damaged file that was found before the window opened
- **files:** Keep the shown commits while a failed history page is read again
- **launch:** Open a launch once when it is sent again after a lost answer
- **settings:** Name left out list elements by their place in the file
- **tabs:** Keep the whole name of a long view without a query
- **diff:** Survive a file that another program shortens and fold its unchanged lines again
- **operations:** Keep the messages of the commits that follow when a rebase continues
- **settings:** Set a file that names a value twice aside instead of refusing every repository
- **changes:** Discard takes the add mark off a file that was deleted since
- **operations:** Say what aborting a cherry-pick or revert of several commits takes back
- **diff:** Compare Git LFS files and filtered files as they are shown
- **files:** Say that git does not know the lines of a Git LFS file
- **diff:** Show transparent, damaged and large images and links named like one
- **files:** List the files of a commit whose blobs are not downloaded
- **diff:** Name the commits of a changed submodule
- **remotes:** Try a background fetch that failed again at the next check
- **github:** Ask again when the user comes back and after GitHub was unreachable
- **diff:** Leave no error behind when a diff closes while its lines fold
- **editing:** Leave nothing unsaved when another program saved the same text
- Keep a held key moving through a list and load only the row it stops at
- **history:** Keep a filter or view chosen right after typing a search
- Select no text while the divider is dragged on Linux
- **git:** Do not wait for a program that a hook left in the background
- **operations:** See a stopped cherry-pick, revert and rebase in repositories with the reftable format
- **git:** Open bare repositories when git accepts only explicitly named ones
- **staging:** Stage the other files when a selected one is gone
- **git:** Ask nothing on the terminal that Burl was started from
- **operations:** Say what is left when a commit cannot be signed
- **remotes:** Say when a server is not known or cannot be reached
- **staging:** Stage files outside of a sparse checkout
- **history:** Tell authors without an e-mail apart and read any date when editing history
- **changes:** Say why the last commit cannot be amended
- **git:** Close the pipes of a finished command at once
- **watcher:** Watch a repository again once the system limit no longer stands in the way
- **stashes:** Stash nothing while a changed file cannot be taken out of the working tree
- **refs:** Show the other branches and the history when one ref is damaged
- **history:** Start "Last 3 months" on the last day of a shorter month
- **lfs:** Find the objects in the store that lfs.storage names
- **git:** Find a Git for Windows that is not on PATH
- **ui:** Wrap long paths in error messages
- **tabs:** Close a tab without waiting for its reads
- **repositories:** Keep working while the drive of one repository does not answer
- **tabs:** Show the whole reason why a tab was not reopened
- **ui:** Keep secondary text readable on notices and changed lines
- **trust:** Ask for trust also when a repository is opened through a link to one of its folders
- **staging:** Stage submodules with `ignore = all`
- **branches:** Ask before losing commits that an unreadable remote branch may have
- **stashes:** Say that the stash was made when another process locks the index meanwhile

### Performance

- Start sooner and run git less often
- Draw the graph and brackets of very large content sooner
- **ssh:** Keep connections ready for the next command
- **windows:** Start git without its launcher
- **history:** Stream the commits of a file and load a failed page again only on request
- **ssh:** Connect again at once after the computer slept
- **git:** End a cancelled git without reading every process of the computer
- Stay fast with tens of thousands of branches, tags and untracked files
- **staging:** Stage and unstage thousands of files in one second
- **tabs:** Show local tabs at the start without waiting for servers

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

