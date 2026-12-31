# Decisions

Architecture and tooling decisions that are not obvious from the code. Newest last.

## Git via the `git` CLI, not a library

Burl runs the user's `git` and parses machine-readable output (`--porcelain=v2`, `-z`, custom `--format`).
This honours the user's git configuration, credential helpers, LFS, sparse checkout and SHA-256 repositories,
and the same commands can run over SSH. Libraries such as LibGit2Sharp lag behind git.

## Local HTTP server with a session token

The UI is a web app in a native window (Photino: WebView2 / WebKitGTK) talking to an in-process Kestrel server.

- Kestrel listens on `127.0.0.1` only, on a random free port unless `--port` is given.
- A random 256-bit token is generated per launch. The window opens `/auth?token=…`, which sets an `HttpOnly`,
  `SameSite=Strict` session cookie and redirects to the app. Every request (API and static files) needs the cookie
  or the `X-Burl-Token` header; otherwise 401.
- The cookie name contains the port, because browsers share cookies of one host across ports.
- The `Host` header must be exactly `127.0.0.1:<port>` (DNS-rebinding protection), otherwise 400.
- A browser `Origin` header must be the app itself (or the development server); otherwise 403. Another site on
  `127.0.0.1` is _same-site_ for cookies, so `SameSite` alone would not stop it.
- Every response has a content security policy: the UI shows the content of repositories anybody can have written, and
  its page may ask for every operation, so it runs and loads only what Burl itself serves (styles may be inline, the
  editor adds them so) and cannot be put in a frame. `Cross-Origin-Resource-Policy: same-origin` keeps another page on
  `127.0.0.1` from using an answer, which it could request without an `Origin` header, as an image for example. A
  development build has no policy, because its API reference needs inline scripts.
- **Generated request handlers.** `EnableRequestDelegateGenerator` writes the code that binds parameters and results
  of the endpoints at build time. Without it ASP.NET Core compiles that code for every endpoint on every start, which
  took more than a third of the time until the first answer. The generator has two traps: it ignores the pattern of
  `MapFallback` unless the handler is a `RequestDelegate` (it would answer every page with 404), and it needs
  `[FromQuery]` and a default value on a list in the query, or the API document calls the list required.
- **Compiled ahead of time.** `PublishReadyToRun` puts native code next to the IL of the published app, so a start
  compiles less: the first answer comes about a quarter sooner, for 10 MB more on disk. A composite image with the
  framework saves another tenth, but every update would be eight times as large.
- **The server starts beside the window.** The web view needs about 300 ms before its first request, as long as the server
  needs to start. `LoopbackListener` opens the port first, so the window can already load the start page while the server
  starts; the connection waits until the server accepts it. When the server cannot start, the window closes and the launch
  ends with the error.
- **Only what the server uses.** `WebApplication.CreateEmptyBuilder` leaves out the default log providers, static web
  assets and the rest a public web server needs, and Serilog gets the assembly of its console sink named instead of
  looking through all of them. Together the window appears about 50 ms sooner. `BurlConfiguration` reads the settings
  files and the environment once for the launch and the server.
- **No data protection.** `AddAuthentication` would also read and write its keys in the user's profile on every start; the
  session cookie does not use them, so only the parts the session needs are registered.
- **Workstation garbage collector.** The web SDK turns on the server collector, which trades memory for throughput
  with up to one heap per core. For one user it keeps 15 to 25 % more memory after some work, at the same speed.

## Stack standard

The project follows a shared stack standard: pnpm 10 workspace, Tailwind CSS 4, Serilog, xunit.v3 with Shouldly
and NSubstitute, central package management, Node 26 in CI.

- **Tailwind with design tokens.** The visual design is defined as CSS custom properties (`docs/design.md`,
  phase "choose the look"); Tailwind's `@theme` maps them to utilities. No component framework.
- **Serilog** writes a rolling log file to `%LOCALAPPDATA%\Burl\logs` or `$XDG_STATE_HOME/burl/logs`
  (default `~/.local/state/burl/logs`). The log never contains file contents.
- **No ICU.** `InvariantGlobalization` is on: text handling is ordinal or uses explicit encodings, so the Linux
  build does not depend on `libicu`.
- **Host tests use the composition root on a TestServer** (`BurlApplication.Build` with `UseTestServer`) instead
  of `WebApplicationFactory`: the entry point parses Burl's own command line and opens a window, which
  `WebApplicationFactory`'s entry-point interception does not fit.

## OpenAPI document at build time

`Microsoft.Extensions.ApiDescription.Server` writes `src/Burl.Host/openapi/openapi.json` on every portable build;
`pnpm gen:api` generates the TypeScript types from it, and CI fails on drift.
The tool starts the entry point with `--applicationName=<assembly>`; the command line accepts that hidden option,
and while the tool runs (entry assembly `GetDocument.Insider`) the launcher serves without opening a window.
RID-specific builds (`dotnet publish -r …`) skip the generation because the target runtime may not run on the
build machine.
Schemas are named after their types; two types with one name would share a schema, so generating the document fails
for them (`SchemaReferenceIds`).

## Running git

- **Read-only unless marked as a write.** `LocalGitRunner` checks every request against `ReadOnlyCommandPolicy`
  before a process starts, and passes `--no-optional-locks` with `GIT_OPTIONAL_LOCKS=0`. A request marked as a write
  (`GitRequest.Writes`, set only by a `WriteSession`) is checked against `WriteCommandPolicy` instead; neither list
  widens the other.
- **Programs by absolute path.** Every program Burl starts (`git`, `ssh`, editors, `gh`) is found by
  `ExecutableLocator`: a full path from the settings, or a name on `PATH`, whose relative entries are skipped. Starting
  a bare name would search the current directory first, which is often the repository itself.
- **The real git on Windows.** The `git.exe` that Git for Windows puts on `PATH` (`cmd`, `bin`) is a launcher, which
  starts `<installation>\mingw64\bin\git.exe` as a second process. Burl starts that one itself (`GitProgram`), so
  a command is one process instead of two. The launcher also adds the directories of git's tools to `PATH`; the real git does
  the same when `MSYSTEM` is not set, so Burl removes the variable. Any other `git.exe` is started as it is. Without a git
  on `PATH`, the directories where Git for Windows is installed are tried: its installer can leave `PATH` alone, and a Burl
  that ran during the installation does not see the new `PATH`.
- **The user's configuration does not reach the parsers.** Settings that change the form of git's output
  (`diff.noprefix`, `diff.interHunkContext`, `log.showRoot`, `log.diffMerges`, `i18n.logOutputEncoding`, …) are
  overridden with `-c` for the commands they affect (`GitCommandLine`), and `GIT_DIFF_OPTS` is removed. Settings that
  choose among correct results (`diff.algorithm`, `status.renames`) stay the user's. `UserConfigurationTests` reads a
  repository through every service with each such setting and expects the same result as without it. Writes keep the
  user's settings, except `i18n.commitEncoding`, because Burl passes commit messages as UTF-8, and `commit.verbose`, with
  which `git commit` cuts every message at a line that looks like its scissors line.
- **Dates are read raw** (`<seconds> <±hhmm>`) by `CommitDate`, which never fails: git stores any date another program
  wrote, and one such commit must not hide the whole history.
- **An abandoned read is killed at once.** `GitObjectReader` replaces a `cat-file` process whose answer nobody waits
  for and ends the old one in the background, so the next read does not wait for the rest of a large file.
- **An unused `cat-file` ends** after `Burl:Git:ObjectReaderIdleLimit` (15 s). It keeps the packs it read from open and has
  the working tree as its current directory. Windows then refuses to delete the old packs, so `git gc` in a terminal
  asks "Unlink of file … failed. Should I try again?", and refuses to rename or delete the folder. On a server the
  process stays, because a new one costs a connection.

## Write operations

- **One shape per operation.** `WriteCommandPolicy` allows each write as one exact command: fixed options, then
  `--pathspec-from-file=- --pathspec-file-nul` where the operation takes paths (`add --all`, `add --update`, `reset --quiet`,
  `restore --worktree`, `checkout --ours|--theirs`). A request that differs in any option is refused before git starts,
  and so is one without a path, which git would apply to all files. git reads the paths from standard input, because a
  Windows command line holds only 32,767 characters. `status` and `diff` take paths only as arguments, so these reads
  are split into several commands (`PathBatches`).
- **Only where the repository allows it.** `RepositoryWriter` assesses the repository again before every write (so
  hooks installed or trust revoked after opening count) and refuses with 409 `writes-not-allowed` unless it is
  trusted or defines nothing that could make reading or writing run a program. Writes never run with the read overrides: an
  empty clean filter or a disabled hook would change what gets committed. The prompt lists the settings from the
  problem's `commandSettings` and `writeCommandSettings`.
- **One write at a time per repository** (keyed by the common git directory, which all worktrees share). git's own
  lock files still guard against other programs: a held `index.lock` is reported as 409 `repository-locked` and
  never removed by Burl. git itself gives up at once at a held `index.lock`, and `git status` of a shell prompt or an
  IDE holds it while it looks for untracked files, so a command that takes the lock waits for its end first
  (`Burl:Git:IndexLockWait`, 5 s). With 100,000 files and a `git status` twice a second this took failed stagings from
  a third to none. A command that failed is never run again: a `stash push` may already have made its stash.
- **HEAD stays where the write has seen it.** git works on the branch that is checked out when it starts, and a write
  waits for the index that another program holds. So a "Reset" or "Amend" asked for on `main` while `git switch` ran in
  a terminal waited for its end and then replaced the commits of the other branch. A write now reads HEAD before it
  looks at anything (`HeadPosition`, beside the settings) and again right before each command that works on the
  checked-out branch or its files: 409 `branch-changed` or `head-moved`, and nothing is done. Cost: one or two git
  processes, 0.4 ms for a staging and 1 to 2 ms for the others.
- **Not between two steps of another command.** One git command uses the index several times, and it is free in between:
  a switch moves HEAD a moment after it has written the index, and a merge that git gives up resets the files, and only
  then applies the local changes again. A write of Burl that took the lock in such a moment worked on the old branch, or
  made the other command fail there, and the user's changes were in no file any more. So a write that uses the index,
  and a save of a file, waits until nobody else has written the index for 250 ms (`Burl:Git:IndexQuietTime`, at most
  `IndexLockWait` in all), before it looks at anything and again before each command. It reads HEAD before that wait, and
  what a terminal has checked out in the meantime is another branch for it. `IndexLock` knows
  the index that Burl itself has written last by its time and length, so writes in Burl do not wait for each other, and
  a `git status` that only holds the lock does not count.
- **A local write runs to its end.** Once it has the repository, neither a closed tab nor an aborted request stops it:
  a git stopped halfway leaves `index.lock` and half of the files behind. Only one that does
  nothing for `Burl:Git:HookTimeout` (10 minutes) is stopped, for example a hook that waits for an answer nobody can
  give. As long as git, a hook or a filter works, it goes on: with a limit for the whole run, a switch that downloads
  large files through a filter was stopped after 10 minutes every time and left half of the files switched. Burl looks
  once a minute whether a process of the write has started, ended or used the processor (`WriteProcesses`). On Windows a job
  object holds all of them together and counts also what they read and write: the shell of Git for Windows starts a program
  through a process that ends at once, so the ids of the parents do not lead from git to a program of a hook or filter. Such
  a program looked idle, and went on writing after git was stopped. The job lets no program leave, because that shell starts
  all of its programs outside of a job that does. When something
  else stops git, or it crashes, git says nothing, so Burl does (422 `git-stopped`); Windows has no exit code for that. A fetch or push stays cancellable, and a pull until its commits are here: git
  then changes files like in a merge, so it runs to its end and the UI offers no Cancel. When Burl ends, the process waits
  for a running write after the window has closed; it gives up the instance lock first, so a new launch meanwhile
  starts its own instance.
- **What a write made is on the disk when it ends.** By default git waits for the disk only with packs (on Windows with
  all objects). After a power cut or a crash of the system a branch may then name a commit whose file is empty: git
  reports a corrupt repository, and does not write the object again, because a file of that name exists. So every
  write runs with `core.fsync=all` (`Durability`), which its hooks inherit; git before 2.36 gets
  `core.fsyncObjectFiles=true`, which covers objects but no refs. A `core.fsync` other than `all`, or a `core.fsyncMethod`, of the
  user's own stays. A commit takes about 20 ms instead of 6, a rebase of 50 commits 1.2 s instead of 0.2. Staging 5,000 files
  would take 15 s instead of 0.4, so from 50 files on `add` uses `core.fsyncMethod=batch`, and Burl then flushes the
  whole file system once (`syncfs`, about 0.1 s): with btrfs `batch` alone is not enough, and no ref names the objects
  yet. The copies of discarded files are flushed before the files go, and the restored files before the copies go.
- **Trees are written ahead.** A commit and a stash need a new tree for each directory with a change and for all of its
  parents, and git flushes them one by one: a commit over 1,000 directories took 3.1 s, one over 60 0.3 s. So from 50
  directories on Burl runs `write-tree` first, or `stash create` for a stash of all changes, with `core.fsyncMethod=batch`
  and one `syncfs` after it (`TreesAhead`). git finds the trees there and writes only the commit: 0.3 s and 0.1 s. For a
  stash this also shortens the time in which a file that an editor saves is lost. When a file has a required filter or
  more than 512 MB, a stash writes its trees itself, because `stash create` would read that file once more.
- **A whole file system is flushed only where that is certain.** `syncfs` reports success also when it did nothing: the
  kernel does not tell the program behind a FUSE file system, so with `ntfs-3g` staging 60 files ended without a single
  flush of the disk, and a network share does not tell its server. So `DiskFlush` has a list of file systems that write
  everything (btrfs, ext4, xfs and others). On any other one each file is flushed on its own, which takes longer. When
  the files are in several directories, each of these is asked, because a disk can be mounted inside a working tree.
- **git's state files are flushed too.** `core.fsync` knows objects, the index and refs, but no other file: after a
  switch `HEAD` is only in memory, like the reflogs, `MERGE_HEAD` and the whole state of a stopped rebase. After a
  power failure an empty `HEAD` means a folder that is no repository, and an empty reflog a list without the last
  stash. So after each command Burl flushes those of these files that changed (`StateFiles`), at the same time: 4 ms
  more for staging, 7 ms for a commit or a switch. With a `core.fsync` of the user's own other than `all` it does not.
- **An operation with a damaged state does not go on.** git takes an empty file for an answer and reports success. A
  rebase whose list of commits is empty leaves out those that remain, a merge without its `MERGE_HEAD` becomes a
  commit with one parent, and with an empty `autostash` the changes put aside do not come back, not even after an
  abort. So commit, continue, skip and abort look at the files first (`DamagedOperation`) and refuse with 409
  `operation-damaged`, which names the file and the way out. An empty list of commits is right only at the last step,
  so it is compared with the step numbers.
- **A stash that git does not list is still shown.** The list is the reflog of `refs/stash`. When its end is lost, the
  last stash is not shown, although the ref names it, and the next stash gets lost in the same place when the end is
  full of zeros. Each entry names the one before it, so the ref and the file tell which are missing
  (`UnlistedStashes`, `isListed`). git adds no entry for the commit that the ref has already, so to bring one back
  Burl stores a copy, then the stash itself, and deletes the copy: at every moment one of them is named. Without any
  reflog `git stash push` deletes the ref first, and with it the last stash, so Burl brings missing ones back before
  it makes a new one.
- **A damaged `HEAD` or `index` is named, with the way to repair it.** With an empty `HEAD` git says "not a git
  repository", and inside another repository it silently works with the outer one. So before it opens a folder Burl looks
  for the first `.git` from there up (`DamagedHeadFile`) and, when only `HEAD` is missing there, names the file and the
  line to write; the last branch comes from the reflog. A damaged index stops every command that needs it (409
  `index-damaged`). `git read-tree HEAD` writes it again without touching a file, unlike `git reset`, which cannot read
  the old one. In a sparse checkout it loses which files are left out, and they would look deleted until
  `git sparse-checkout reapply`. Burl does neither by itself: what was staged would be gone without a question. Both are
  steps of the repair, which the user starts.
- **A repository does not go on without its settings.** git writes the config without waiting for the disk too, also when
  a push sets the upstream of a branch. With an empty one git goes on: no remotes, no local filters, so a file that they
  should change would be stored as it is, and on Windows without `core.ignoreCase` and `core.fileMode`. git never leaves an
  empty config itself, so Burl still reads such a repository but writes nothing (`DamagedConfigFile`, 409
  `config-damaged`). A config of zeros stops git altogether, and opening says the same. The way out is `git init` in the
  same folder: it makes the settings again that git needs and changes nothing else, but only when it is told the formats of
  the objects and refs, which Burl reads from the files. Whether the
  file system tells upper from lower case git finds out only for a new repository, so `core.ignorecase` has a command of
  its own. The names of the remotes come from their branches.
- **Branches that got lost all at once are not taken for deleted.** `git pack-refs`, a part of git's automatic clean-up,
  moves the refs into one file and deletes theirs, and no version of git waits until that file is on the disk. When a
  power failure leaves it empty, git says nothing: the branches and tags are gone, and the next clean-up deletes commits
  that only they had. So the list of branches and every write look at the end of the file first (`DamagedRefFiles`) and
  refuse with 409 `refs-damaged`. An empty file alone is no damage, because other programs than git leave one, but a
  reflog without its ref is: git deletes both together. The last commits of the branches come from there, as commands to
  run in a terminal. With the reftable format the list of the tables has the same weakness, and there the names of the
  files tell what belongs into it.
- **git never works with the repository around.** When git does not recognize the open repository, because `HEAD`,
  `objects` or `refs` is missing, it takes the next one above, and staging or stashing would change that one without a word.
  So every command of an open repository gets the folder above it as `GIT_CEILING_DIRECTORIES` (`BoundedGitRunner`), where
  git ends its search. `--git-dir` would do the same, but it lifts the check of who owns the repository. The list
  separates folders with `:` (`;` on Windows) and cannot name one that contains it; there only the check of `HEAD`
  before each request remains. Hooks inherit the variable: it only hides repositories that lie above the open one from
  folders beside it.
- **Nothing is stored beside damaged objects.** Other programs do not wait for the disk, so after a power failure the
  repository can have object files that are empty, full of zeros or half written. git takes such an object for stored: `add`,
  `commit` and `stash` do not write the content again and report nothing, the status is clean, and the next switch deletes the
  only good copy. So before a command that stores something Burl reads the newest 1,000 objects that are in no pack
  (`LooseObjects`), and later only those in directories that changed. When some are damaged, nothing is done (409
  `objects-damaged` with the files, which a repair restores or moves out of the repository). The first write takes about 60 ms
  longer.
- **No file goes whose content git cannot read back.** A switch or a reset replaces files without changes, because git has
  them. When the object is damaged it does not, and the file is the only copy. The check that looks for missing contents
  (`MissingContents`) therefore looks also at the ones that get replaced, reads all of them that are in no pack, and refuses
  with 409 `contents-damaged`. `cat-file --batch-check` alone does not notice an object that is half written.
- **A repair restores only what is proved to be the same.** The id of an object is the checksum of its content, so Burl may look
  anywhere for the content and still cannot restore a wrong one: what does not have the checksum is listed as lost, and nothing is
  guessed. A file comes from the working tree (as git would store it, or as it is), a directory from the index. The reflog has the
  author, the time and the parent of a commit, and `COMMIT_EDITMSG` its whole message (`RecordedCommits`). A power failure right
  after a commit takes the index with the objects of the commit; then the directories are looked for in the working tree
  (`DirectorySearch`). The commit has what the one before it had, except for some of the files that differ now, and all choices of
  these are tried. That covers 14 changed files in a directory; with more only the usual commits are tried, such as one of
  everything. When the commit before cannot be read either, the nearest older one that can says what has not changed
  (`CommitHeaders`). All searches of an inspection share one amount of work (`SearchBudget`), so a repository with many lost
  commits does not keep the user waiting. In random repositories that lost everything of their last commit, those that stayed
  unreadable were the ones where a file of the commit was changed or deleted later, or where the commit had amended one that
  cannot be restored itself.
- **What a repair cannot restore.** Signed commits, because the signature is nowhere else. Merges, cherry-picks and rebased
  commits, because their entry in the reflog does not have all of the commit. The message of an older commit when it is more than
  a subject. File names with a line end. In a reftable repository no commits, because git does not show an entry of the reflog
  whose commit it cannot read. In a partial clone no directories that only the working tree has, because to compare them would
  download others, and nothing without a file is listed, because it may never have been there. In a working tree with more than
  100,000 files or 4 GB, contents that only the largest files or those written before the others have; the dialog says how many
  files it has not looked at. What is damaged in a pack, or in another
  repository that this one borrows objects from: git stores nothing that it has there, so the dialog says so and names the other
  repository. The dialog also names `git fetch --refetch`, which downloads objects again that were pushed.
- **What counts as damaged.** Burl reads the whole file of an object and compares the checksum. Some readers of git do not notice
  a few bytes after the end of an object or a missing part of its checksum, and others then fail, so both count as damage. The
  content is whole then, and nothing else may have it, so Burl writes the file again from it: beside the damaged one, which it
  replaces at once after its checksum was verified (`LooseObjects.RewriteAsync`). git would refuse to store the object as long as
  the damaged file is there. An object whose name is in upper case, as after a copy through a disk that knows no case, is looked
  up under its name in lower case as git does it.
- **A repair does not add to the damage.** The inspection (`RepairInspector`) only reads. The repair does what the list showed,
  and refuses with 409 `repair-outdated` when something else is damaged by then. Every damaged file is copied to Burl's state
  directory and flushed to the disk before it leaves the repository, and stays there for 30 days. The files of the working tree
  are not changed. git itself stores the objects and writes the index (`hash-object -w`, `read-tree`) through the same policy and
  trust as other writes, and each object is read again at the end. git writes the index to a file beside it (`--index-output`) and
  notes the times of the files there, and that replaces the damaged one under `index.lock` only while it still is the damaged one:
  another tool may have written a good index meanwhile. Undo knows the hash of exactly what was written, so it refuses (409
  `repair-undo-conflict`) when anything has used the index since. When a damaged file cannot be copied, nothing is done (409
  `damaged-files-not-copied`). One that cannot be deleted stays, and the rest is repaired. Every step leaves a repository that the
  next inspection can go on from, so a second power failure does no harm. Objects that stay lost are moved away too: git then says
  that they are missing instead of taking them for stored.
- **Undo of a repair brings back `HEAD` and the index only.** Those two can be wrong for the user: the wrong branch, or an index
  whose staged changes another tool may still read. A restored object is the same byte for byte, and to put the damaged one back
  could take the only good copy.
- **A folder that looks like a bare repository** can be one of the user's files. git looks for `HEAD` in it, which may be the
  damaged file, so Burl takes it for a bare repository only when no folder above has a `.git` with a repository (`GitFolder`).
- **Burl writes `HEAD` itself.** Without it git does not see a repository, so no command of git can write it. Burl does it as git
  does, through `HEAD.lock` and a rename, and lists only branches that no other worktree has checked out. The user confirms the
  branch, which the reflog suggests; no program runs for that. In the middle of a rebase the reflog names the commit.
- **An index is not written again during a merge or in a sparse checkout.** Its conflicts were only in the index, and git would
  take each file for resolved. In a sparse checkout the files that are left out would look deleted. The dialog names the commands
  for a terminal instead. No file tells that a stash left conflicts or that files were marked `skip-worktree` or
  `assume-unchanged`, so the dialog says that a new index does not have these.
- **The check of everything reads what git prints.** `git fsck --connectivity-only` runs only on request, because it takes minutes
  in a large repository. git 2.47 reports an empty directory object and still ends with 0, and every version calls the empty tree
  missing that git knows without a file, so the lines count and not the exit code.
- **A write ends with git, not with its output.** A program that a hook leaves in the background holds git's output
  open, so waiting for the end of the output kept a commit running for as long as that program did. Half a second
  after git has exited its output counts as complete; the rest is read and dropped, as a closed pipe would end the
  program. On a server ssh itself waits for such a program.
- **Nothing asks on a terminal.** ssh, `ssh-keygen` and hooks open `/dev/tty` to ask something, and a user who started
  Burl from a terminal looks at the window: the commit seemed to run until it was ended after 10 minutes. On Linux Burl
  gives its controlling terminal up at the start (`TIOCNOTTY`), so all of them fail at once and say so, as after a start
  from the menu; Ctrl+C in the terminal still ends Burl. `SSH_ASKPASS_REQUIRE=force` makes OpenSSH use the user's askpass
  window everywhere, or fail. gpg-agent asks with the pinentry program the user configured, also on the terminal that
  `GPG_TTY` names.
- **Writes use the runner without overrides** and the same global arguments as reads (`--literal-pathspecs`, C
  locale, no prompts).
- **Unstaging** is `reset --quiet` with paths, which also works before the first commit, when `restore --staged`
  has no HEAD to restore from; with paths, `reset` never moves HEAD. When a file was deleted after it was staged, the index
  has its only copy, and git drops it without a word. So such a file stays staged (409 `files-in-the-way`, nothing is
  unstaged), also when only some of its lines are to be unstaged: discarding the deletion brings the file back, and staging the
  deletion gives it up. The same goes for a missing file whose deletion git does not show, because it is outside of a sparse
  checkout or marked with `update-index`: it has to be committed first. A file that was changed since is unstaged as git does
  it, because the folder has it, and so is a deleted one whose content is in HEAD, for example under its old name.
- **Staging** is `add --all` with paths. git stages none of them when one is gone meanwhile, and refuses those outside of a
  sparse checkout, also a conflicted one. The user chose them from the list, so Burl runs it again without the missing
  ones, or with `--sparse`. Since 2.54 git leaves out submodules with `ignore = all` without an error, so in a repository
  with `.gitmodules` those among the paths are staged once more with `--force`. When a file has taken the place of a folder,
  or a folder that of a file, git takes what was staged there out of the index. If the folder does not have that file any more
  and the user did not choose it too, nothing is staged (409 `files-in-the-way`).
- **A thousand paths or more.** git compares every path with every index entry: 9 s to stage and 7 s to unstage 30,000
  files. When the paths are all changes of the status, and there is no conflict and no sparse checkout, the command gets
  the single path `.` instead (`add --update`, `add --all` or `reset --quiet`), which takes 0.5 s. Discarding never does:
  a file changed meanwhile would be lost without a copy.
- **A file that is being staged** stays in the list until the status is read again. The selection passes over it and
  another Space leaves it alone (`useLeaving`), so files can be staged faster than git answers. At the end of the list
  the selection went back to such a file, and the next Space did nothing.
- **Discarding keeps a copy.** Before `restore --worktree` or deleting untracked files, Burl copies every file it
  will change (content, Unix mode, symlink target) to `discarded/<id>` in its state directory, with a manifest of the
  state each file has afterwards. Undo puts the files back only when none of them has other content by then (409
  `discard-undo-conflict` otherwise) and then deletes the copy; a file that is missing or already back does not stop
  it, so an undo that failed at a file another program holds can be repeated. It first writes all files into a
  directory `.burl-undo-<id>` in the working tree (`ReturningFiles`), which its own `.gitignore` hides, and only then
  removes and moves anything, so a full disk or an unreadable copy leaves everything as it was. On Windows a read-only file is
  discarded like any other, as git does it. A copy that cannot be removed loses its manifest, goes when it expires, and
  stops neither the discard nor the undo. A discard that fails halfway keeps the copies of the files it discarded until
  then. When Burl or the computer stops in the middle, or the end cannot be recorded, the manifest has no states. Such a
  discard is listed as interrupted, with the files that are not as they were before, and a notice leads to it when the
  repository is opened. So is an undo that left its directory behind. Nobody knows whether its files were edited since, so the undo replaces one only when git has its
  content as an object (`hash-object` without `-w`, the only form allowed). A file that another program writes while the copies are made stops the discard before it starts, and one written
  before it would be deleted stays (409 `discard-files-changed`): no copy has its new content. **Restore discarded changes…** lists the discards of the working tree that still have a copy. Copies expire
  after 7 days, or sooner when all of them take more than 2 GB: the oldest go first, at the next discard, at the start
  of Burl and once a day. One discard may copy at most 512 MB (`Burl:DiscardBackups`); above that the user is asked to
  discard without undo (413 `discard-too-large`). Ignored files, staged changes, submodules and nested repositories are
  never touched; a conflicted path is refused. So is a path whose old version would replace a file that is not part of
  the discard, for example an ignored file in a directory that took the file's name: `restore` removes such files
  without a word. A file that is only marked for adding (`git add --intent-to-add`) loses the mark and is deleted like
  an untracked one, because `restore` would leave it behind empty; undo brings it back untracked. When such a file is deleted already,
  only the mark goes: the status shows it like a deleted empty file, so `diff --cached --ita-visible-in-index` tells
  the two apart.
- **Staging lines.** The client sends the hunks it showed and the selected line numbers; the host diffs the file
  again (`diff -U0`, the user's algorithm, no whitespace ignored) and refuses with 409 `diff-changed` when the hunks
  differ. It copies the selected lines from git's own output into a patch (bytes as git printed them, never decoded)
  and runs `apply --cached --unidiff-zero` (with `--reverse` to unstage a HEAD→index patch). Staging turns unselected
  removals into context and drops unselected additions; unstaging does the opposite. A last line without a
  newline gets one when selected lines follow it, or git would join them. New, deleted, renamed and binary files are
  staged whole.
  In the side-by-side diff each ribbon carries a `+` (stage) or `−` (unstage) button on the working-tree side, next
  to the revert arrow on the other side; it sends the whole hunk as the selection. The buttons are disabled with the
  same reasons as `Alt+S` (whitespace ignored, unsaved edit, another write running, git stores another form of the
  file).
- **Committing** is `commit --quiet --cleanup=whitespace --file=-` (with `--amend` to replace the last commit): the
  message comes on standard input exactly as written, so no editor starts and lines starting with `#` are kept. The
  repository's hooks run (a repository that allows writes is trusted or defines none) with `Burl:Git:HookTimeout`
  (10 minutes). Exit code 1 is git refusing (nothing staged, a hook failed) and becomes 422 `commit-refused` with
  git's or the hook's output, and so does a commit that git could not write; a missing `user.name`/`user.email` is 409 `identity-missing`, whose
  message offers to set them (see [Git settings](#git-settings)). Burl never makes an identity up and never passes `--no-verify`.
- **Amending** names the commit it replaces, and the host refuses when HEAD is another one by then (409 `head-moved`,
  as for undo, reset and "Edit history"). The choice belongs to that commit: it stays when the view is left, and is
  given up, with the message it filled in, when another commit becomes the last one.
- **The message being written** outlives a restart of Burl and a closed tab, together with the choice to amend. It is in
  Burl's state directory (`commit-drafts`, one file per working tree, readable only by the user), never in the
  repository. The page saves it 300 ms after a change, one save after the other (`/api/repos/{id}/commit-draft`), and
  before a tab closes or a commit starts. A tab whose message cannot be saved stays open. What is not saved yet is also in the session storage of the page, for a reload,
  and only until it is saved. When the message cannot be read, Burl says so and waits for the user to try again or to
  write a new one, so an empty field does not replace it; a failed save is shown too. The commit itself removes the message that it used, so a window closed meanwhile does not bring it
  back; a message changed since stays. One that did not change for 90 days is removed.
- **Signing** follows the user's config (`commit.gpgSign`, `gpg.format`). When it fails because nobody unlocked the key,
  the answer says to unlock it in gpg-agent or ssh-agent, which the messages of gpg and `ssh-keygen` do not say. A merge,
  rebase or cherry-pick is then in progress (409 `operation-stopped`; a merge ends with 128, not 1). A revert is not: git
  leaves only its changes staged, which is 409 `revert-not-committed`.
- **Commit template:** `GET …/commit-message` returns the text of `commit.template` without comment lines
  (`core.commentChar`) and the last messages. git's own rule applies: the unchanged template is not a message. A
  template named by the repository's own config is read only from its working tree, so a repository cannot make Burl
  read other files or open a Windows network share; the user's own config may name any file.
- **Undoing the last commit** is `reset --quiet --soft <parent>`: only the branch moves, and the commit's message goes
  back into the message box. The client sends the commit it showed (409 `head-moved` when HEAD is another one). The
  first commit and merges are refused (422 `commit-not-undoable`), and a commit that a remote-tracking branch contains
  is 409 `commit-published` until the user confirms it. A remote-tracking branch that git cannot read may contain it, so
  it asks the same question with `isUnreadable`.
- **Resetting the branch** to a commit is `reset --quiet` with `--soft`, `--mixed` or `--keep`, as the user chooses what
  happens to the changes of the commits that leave it. `--hard` is not in the allowlist: `--keep` drops the same
  changes but refuses when that would lose an uncommitted one. `--keep` compares only the times and sizes in the index, so
  `update-index -q --refresh` runs before it; otherwise a file saved without a change would count as an uncommitted one.
  HEAD and pushed commits are checked as for undo. `--mixed` and `--keep` also make the index match the commit, so what is
  staged of a file that was changed or deleted since would be nowhere: 409 `files-in-the-way` names such files. The same goes
  for a merge, rebase, pull and history edit with an automatic stash, which git brings back without the index.
- **Cherry-pick and revert** apply one commit (`cherry-pick <id>`, `revert --no-edit <id>`). One that stops at conflicts
  is concluded with a commit from the message box, like a merge (git keeps the original author of a cherry-pick), or
  aborted. One that would make an empty commit is taken back and reported as 409 `nothing-to-apply`. One of several
  commits, started outside Burl, is in progress until the list in `sequencer/todo` is done, also between two of them when
  no `CHERRY_PICK_HEAD` or `REVERT_HEAD` exists: once the current commit is made, Burl continues with the rest
  (`--continue`), and it can skip the current one (`--skip`). Aborting takes the commits made so far back unless one
  was made since git stopped (HEAD is not in `sequencer/abort-safety` any more), so the question says which. Continuing before that is 409 `commit-pending`, because git
  would make the commit itself and drop the lines of its message that start with `#`.
- **Tags** are plain (`tag --no-sign`, so `tag.gpgSign` does not ask for a message) or, with a message from standard
  input, annotated. Deleting one never touches the remote, and only the tag that was seen is deleted (409 `tag-moved`),
  because git keeps no log of tags.
- **Branches.** Switching is `switch --quiet --no-guess` (never creates a branch from a remote one by guessing) and
  checking out a commit is `switch --quiet --detach`; a dirty working tree that would be overwritten is git's to
  refuse, and its message comes back as 422 `git-refused`. Creating is `branch --no-track <name> <start>` from a
  commit id or a full ref name, or `branch --track` from a remote branch. Creating and switching creates the branch,
  switches to it and deletes it again when the switch is refused: `switch --create` writes the files and the index
  before it finds out that the name cannot be created (`feat/x` beside `feat`) and leaves them so. Only before the
  first commit it is that one command, because HEAD may name the new branch already. Deleting is
  `branch --delete`; git's "not fully merged" becomes 409 `branch-not-merged` with the branch's last commit, and only a
  second, explicit confirmation of that commit sends `--delete --force`. A branch that has moved since is kept (409
  `branch-moved`): git deletes its reflog with it, so newer commits would be hard to find. Renaming is `branch --move`;
  `--force` is added only for a change of letter case, which git on Windows would refuse because it takes the branch
  itself for one with the new name.
  Names are checked with the rules of `git check-ref-format --branch` before git runs (tests compare both), and
  every name or start point is checked with `rev-parse --verify --quiet` first. `--end-of-options` is not used
  because git 2.30 lacks it; values that start with `-` are refused by the policy instead. Only exit code 1 without
  an `error:` line means that there is no such object (`WriteSession.ResolveAsync`). git ends with 128 when it runs out of
  memory or cannot read a file, but git 2.47 with 1 for a commit it cannot read, and newer ones for the parent of such a
  commit. `cat-file --batch-check` even says `missing` then; a check that took this for a missing `HEAD` or stash would be left out, so
  the write is refused.
- **Commits without a branch.** git lets a switch leave commits that were made on a detached HEAD and warns only afterwards;
  then no list shows them, and only the reflog of HEAD keeps them for a while. So a switch, a checkout of a commit and a new
  branch with a switch first count the commits of HEAD that neither the target nor any ref has (`rev-list --count`), and
  409 `commits-left-behind` names the last one. The UI offers to keep them on a new branch; leaving them needs that commit in
  the request. A stash does not count as a ref here, because it goes when it is applied. When git cannot count, for example
  because an object is unreadable, the question comes too. During a merge, rebase, cherry-pick or revert git refuses the switch itself.
- **Ignored files in the way.** git refuses to overwrite an untracked file, but overwrites an ignored one without a
  word (`switch`, `reset --keep`, `merge`, `rebase`, `cherry-pick`, `revert`, `stash apply`), and deletes it
  when the branch is left again. That file is often the only copy, like a `.env` that was tracked once.
  `--no-overwrite-ignore` exists only for `switch` and a fast-forward, so `FilesInTheWay` finds out before each of these
  writes which paths git will create (`diff` and `log --raw` against the index), and 409 `files-in-the-way` names those
  that exist and are not tracked. Nothing is done then, not even for untracked files that git would refuse itself, so a
  rebase does not stop in the middle because of one. A merge can also move an added file into a directory that the other
  side renamed, a path no commit has: `RenamedDirectories` goes through every merge a write consists of (each commit of a
  rebase, a history edit or a cherry-pick of several) and counts every directory whose files changed as the new one,
  because the choice is git's. It may refuse a write that git would have done without a loss, never the other way round.
  `--abort` and `--skip` overwrite ignored files too, but they are the way out of an operation: Burl copies such a file
  with the others it copies then, and refuses only a folder in place of a file or the other way round.
- **Staged files in place of a folder.** Where a path is a file in one of HEAD, the index and the other commit, and a folder
  in another one, git looks only whether the files are as in the index, not whether HEAD has them too (`switch`, a
  fast-forward, `reset --keep`, all versions so far). A staged change or a new staged file is then gone from the index and
  the disk without a word. `FilesInTheWay` looks for files of the index in or above the paths that change from HEAD to the
  commit, and 409 `files-in-the-way` names the staged ones. In all other places git refuses to replace staged changes
  itself; the tests go through all combinations with real git.
- **Work inside submodules.** A write never enters a submodule: every one runs with `submodule.recurse=false`. With that
  setting `switch`, `reset --keep`, `checkout --ours` and the `reset --merge` inside of `merge --abort`,
  `cherry-pick --abort` and `--skip` move a submodule to the recorded commit with a reset that drops its changed files
  without a word and leaves commits made on no branch to its reflog. After a switch the submodule is therefore listed as
  changed until the user updates it, as git does without the setting and Burl after every pull. The other danger needs
  no setting: when a commit has a file or a link in place of a submodule, git deletes the submodule's directory with
  everything in it, also a repository whose `.git` is inside and exists nowhere else. `FilesInTheWay` takes the files of a
  submodule for files that git does not track, so the write is refused (409 `files-in-the-way`), abort and skip too. Only an
  empty directory, as of a submodule that is not checked out, does not stop it.
- **Content that git does not see.** `stash push`, `rebase.autoStash`, `merge.autoStash`, `rebase --abort` and `rebase --skip` run `reset --hard`, and
  so does every real merge that git (2.38 and later) refuses, for example because of local changes: it then brings back
  only what a stash has. Lost without a word is what stands in place of a tracked file (a folder, a whole repository, or a
  file or link in place of its folder) and what `git update-index --assume-unchanged` hides. `UnseenFiles` finds both with
  `diff --raw` and `ls-files -v`: 409 `files-in-the-way` for the first, 409 `marked-files-changed` for the second. A stash
  is also refused when something stands in place of a new staged file: it has both, and cannot be applied. A merge
  that git would refuse is not started at all: 409 `local-changes-in-the-way` when anything is staged or the merge writes a
  changed file (`TouchedAsync`, which also counts files that git moves: the target of a rename, and a file whose name is
  that of a folder on the other side). `reset --hard` leaves changes
  that `--skip-worktree` hides, but a conflict overwrites them, so a merge, rebase, cherry-pick or revert that touches
  such a file is refused with `marked-files-changed` too. Commands that only write the files of commits otherwise lose
  nothing but a link in place of a folder, so they are refused only when they write below it. Abort and skip copy marked
  files like the others. git can also give up a merge for a reason that nobody sees before, such as a full disk. Before a
  merge that would reset them then, `MarkedCopies` therefore stores the files that `--assume-unchanged` hides as objects,
  and writes back those that git has reset. A file that cannot be copied stops the merge before it starts
  (`marked-files-changed`); when one cannot be written back, the answer says which `git cat-file blob` prints it (409
  `marked-files-reset`).
- **Local changes that older git replaces.** The merge of git before 2.34, and of a stash before 2.37, does not always
  notice that a file has local changes: when one side renamed a folder and both moved a file out of it, git replaces the
  file with that of the other side, and what the user wrote is nowhere. The strategy `recursive` does it in newer git too, until
  2.50. So Burl looks for such files itself before a cherry-pick, revert or merge (409 `local-changes-in-the-way`), and with
  older git also before a stash and before the rest of several commits. A rebase starts only without local changes. Which file
  git takes for renamed depends on its version and settings, so with older git, with a stash and for changes that git does
  not see every file counts that may be one, or may be where git puts a file of a folder that is gone on one side. Newer git
  protects the files itself; there only the renames count that `git diff -M` finds. For a merge the files of folders that
  may be renamed count there too, because git gives such a merge up only after it has begun, and then resets the files. When a branch
  added and deleted about a thousand files or more, `git diff` does not look for all renames, so every new file counts.
- **Changes that git puts aside.** With `merge.autoStash` and `rebase.autoStash` git stashes the local changes, but in no
  list: until the operation ends only the ref `MERGE_AUTOSTASH` or the file `autostash` of the rebase names them. When the
  operation ends git applies them and overwrites ignored files that were made meanwhile, so continue, skip and the commit
  that ends a merge look for those first (409 `files-in-the-way`), and abort copies them. git also forgets the changes:
  `merge --abort` deletes the ref before it finds out that it cannot reset the files, a merge without a name and e-mail or
  a killed one leaves the ref behind without a merge in progress, and before git 2.47 so does a rebase that a hook
  refuses. After a `merge`, `rebase` or `commit` that failed, `AutoStash` puts the ref back while the merge is in
  progress, and otherwise moves the changes to the list of stashes and says so (409 `changes-put-aside`). When Burl or the
  computer stops as well, or git runs on the command line, nobody does that. The ref does not keep the commit from `git
gc`, which deletes it after two weeks, and the next merge overwrites the ref (git 2.36) or is refused with `reference
already exists` (git 2.56). So the status names such a commit (`leftStash`: the ref is there and `MERGE_HEAD` is not,
  which is also so after `merge --squash`, until the commit), a notice offers to add it to the stashes, and a merge, pull,
  rebase, cherry-pick or revert in Burl adds it first, because git would apply it in the middle of the commits of the last
  three. When git can neither apply the changes nor add them to that list, for example on a full disk, it only prints
  `cannot store <commit>`, and a rebase still ends with success. `AutoStash` reads that message after every write, adds
  the stash to the list, and names the commit when that fails again. `pull.autoStash` (git 2.51) takes the place of both
  settings in a pull. git also ends with success when it could not apply the changes, for example because a hook changed
  the same file, and leaves them in the list with one line on its standard error. Burl reads that line too (409
  `changes-put-aside`), but not when the changes are back with conflicts, which the status shows. Changes that are back can
  have other line endings than before, see "Binary files in changes that git puts aside". git brings them back without what
  was staged, so a file that was staged and then changed again or deleted loses its staged content. Burl does not start an
  operation then, but one that began on the command line can end in Burl: after `Applied autostash` it looks for such files,
  and when there is one, it adds the stash to the list and says so (409 `changes-put-aside`).
- **Changes that a merge resets.** Since git 2.38 a merge that git gives up, for example at a file that it cannot write,
  resets all tracked files and then applies the local changes again, those of files outside the merge too. When that
  fails as well, git does not say so: on a disk that another program had filled, a change in a file that the merge does
  not touch was gone, and only a commit without a name had it. So before a merge that is no fast-forward `MergeRollback`
  makes such a commit itself (`git stash create`, when there are local changes), and when git has given up the merge, it
  compares the files and the index with it. What is missing goes to the list of stashes (409 `changes-put-aside`), or
  the message names the commit when the disk has no room for that either. Cost: about 10 ms for a merge with local
  changes, nothing without them.
- **Files that git cannot replace.** One file that another program has open on Windows, or that is in a protected folder,
  stops git in the middle: a fast-forward, reset, cherry-pick or rebase leaves the files written so far as if the user had
  changed them, `switch` even ends with success, and the old content of the file then looks like a change that takes back
  the other branch's work. When git refuses a merge or makes an automatic stash meanwhile, its `reset --hard` stops at
  the file and the changes of all others are in no stash. Before every write Burl asks for each file that git will write
  or delete whether that is possible (`HeldFiles`), and does nothing when it is not (409 `files-held` with the paths).
  On Windows nobody may have the file open, not even for reading and with its deletion shared, because before Windows 11
  the name of a deleted file stays taken until the last program closed it; a scanner that has it open for a moment is
  waited for. The question is asked with the same rights as git has: in Git Bash an administrator deletes also files that
  deny it. Elsewhere only the folder has to be writable. A program can still open a file while git runs, so
  `WriteSession` reads git's messages about files it could not write, and 409 `files-not-written` says whether git went
  on to the end and what to do with the files. Discards and their undo are checked the same way.
- **Filters that must not fail.** git runs a filter with `filter.<name>.required` file by file while it changes the working
  tree. When one fails, for example because Git LFS cannot reach its server, is over its quota or is not installed, git
  stops at once: files are rewritten or deleted, the branch is the old one, and all of that looks like changes of the user.
  So `RequiredFilters` runs these filters beforehand, as the last check of a write: `cat-file --batch --filters` on the
  contents that the write puts into files, with the attributes of their commit (`attr.tree`, git 2.43; older git takes
  those of the working tree). When one fails, nothing is done (409 `filter-failed` with the output). Git LFS stores
  what it downloads, so the write itself only copies it; objects that are there already are not run through the filter, except the
  smallest one, which shows that the program works. The downloads run four at a time, slower than in a checkout, where Git
  LFS asks for them together. A filter that fails only during the write is reported as `files-not-written`, also when git calls
  it a success because the filter process never returned a file that it had put off.
- **Files that do not fit on the disk.** On a full disk git stops in the middle of nearly every write that changes files,
  says only `unable to write file` without a reason, and an automatic stash can end in no list. So `DiskSpace` adds up
  before the write what it needs: the files it writes (`cat-file --batch-check`, for Git LFS the size in the pointer and once
  more what is downloaded), the user's changes that go to a stash and back, the index and 16 MB for all the rest. The old
  contents of replaced files do not count as free, because a snapshot may keep them. When the disk of the working tree
  or of the repository has less, nothing is done (409 `disk-full` with both numbers), and after the copies for an undo are
  made Burl looks again. Staging and committing are not checked: git itself changes nothing when they do not fit. A
  file system that does not tell its size is not checked, and `Burl:Git:CheckFreeSpace=false` turns the check off for one
  that tells it wrong.
- **Files that git cannot create.** Most file systems take names up to 255 bytes, on Windows 255 characters, so a file
  with 90 Chinese characters in its name from a Mac or Windows does not exist on Linux. git notices it before the write
  only when the file's folder exists already. Otherwise `switch` ends with success and the file looks deleted, other
  writes stop in the middle, and an automatic stash is lost because its `reset --hard` fails. `LongNames` checks every
  file that a write creates, and every tracked file before a write that resets the working tree or whose abort does (a
  rebase): 409 `names-too-long`. A clone is the exception, because its files are not known before: git leaves the
  repository with an empty index then, so all files look deleted and the deletion staged, and 422
  `clone-not-checked-out` says how to get them.
- **Branches whose names are the same here.** git keeps a branch in a file with its name until `git gc` moves all of them
  to `packed-refs`. On a disk that does not tell upper and lower case apart (`REFS` exists) it then creates `Topic` beside a
  packed `topic` without a word, and takes the commits of `Topic` for those of `topic`: a commit goes to the wrong branch, and
  `branch --delete topic` checks whether `Topic` is merged and deletes both. Beside `Fix/one` it stores `fix/two` as
  `Fix/two`, and after the next `git gc` HEAD names a branch without commits. So Burl (`SharedRefFiles`) refuses a new name
  that differs from another one, or from its folder, only in letter case (409 `name-collides`), and for tags the same. When
  such names are there already, from a terminal, it neither switches to, starts from, deletes nor renames a branch
  whose file belongs to another one, nor commits on it, and says that `git pack-refs --all` separates them (409
  `names-shared`). A current branch that git has under another spelling can be switched to by that name, which only
  changes HEAD when git takes it for a branch without commits. When a fetch cannot store two such branches of a remote, it
  names them (409 `remote-names-collide`). The reftable format has none of this.
- **Files whose names are the same here.** In a repository from Linux `File.txt` and `file.txt` can be two files. A clone on
  Windows writes one over the other and ends with success; only a warning on standard error names them. The second one
  then looks changed, and a commit of that replaces its content by that of the first. 422 `names-collide` says so.
- **A failed `post-checkout` hook is not a refusal.** git runs it after `switch`, `restore` and `checkout` have done
  their work and ends with its exit code. Burl looks whether HEAD moved to the target, or whether every file was
  written, and then reports 422 `checkout-hook-failed` ("Done, but a hook failed") with the hook's output; a discard
  still deletes its untracked files and can be undone.
- **Fetch, pull and push** run with `--progress`; the runner reads standard error as it comes, splits it at carriage
  returns and newlines and reports every line (`GitRequest.StandardErrorProgress`), and keeps only newline-ended
  lines as the error text. The client picks an operation id, subscribes to
  `GET …/operations/{id}/progress` (server-sent events: `ready`, then the latest `progress`), and sends the id with
  the request, so the request itself keeps plain problem details; cancelling aborts the request, which stops git, and
  `canCancel` in the progress says when it no longer does.
  Ended ids are remembered for a minute, so a subscriber that comes late gets the end instead of waiting for it.
  `Burl:Git:NetworkTimeout` (30 minutes) limits the time without progress, not the whole transfer: a large repository
  can take hours on a slow line, and a stopped clone is removed.
- **Credentials** come only from git's own credential helpers and the SSH agent: `GIT_TERMINAL_PROMPT=0` stays, and
  a missing or refused credential is 422 `remote-authentication-failed` with git's output, and so is a server whose host
  key ssh does not know, with the advice to connect once in a terminal. Repository-local settings
  that run programs or redirect the connection (`remote.<name>.uploadpack`, `core.askPass`, `http.proxy`,
  `url.<base>.insteadOf`) and remotes on this machine, whose hooks a push runs here, need trust.
  Submodules are never fetched or pushed (`--no-recurse-submodules`): their config is outside the trust check.
- **Background fetch** is off until the user turns it on (`fetchInBackground`), because it contacts the remotes of every
  open repository. `BackgroundFetchService` fetches each one every `Burl:BackgroundFetch:Interval` (10 minutes) with
  `fetch --quiet --no-recurse-submodules --no-write-fetch-head --no-prune-tags --all`; repositories on servers and those that do not
  allow writes are skipped. git before 2.41 forgets `--no-write-fetch-head` when it fetches all remotes, and a pull in a
  terminal could then merge the wrong commit from `FETCH_HEAD`, so Burl names the remotes one by one there. It does not
  hold the repository's write lock, so a slow remote never delays a commit, and the user's own fetch, pull or push
  cancels it (`RepositoryWriter.RunInBackgroundAsync`). Nobody is there to answer, so askpass programs, ssh prompts
  (`BatchMode`, unless the user has an ssh command of their own) and the windows of the Git Credential Manager are off.
  Failures are only logged; the first one is tried again after 30 seconds, because the network of a computer that slept
  comes back a little later.
- **A fetch keeps local branches.** A remote may be set to write them (`remote.<name>.fetch = +refs/heads/*:refs/heads/*`):
  git then moves a branch away from commits that were never pushed, and with `fetch.prune` deletes the branches that the
  remote does not have, the current one and its reflog included. A fetch in the background, which nobody asked for,
  writes only branches of remotes and new tags: a remote set to write anything else gets just the refspecs into
  `refs/remotes/` (`--refmap= --stdin`; without `--refmap=` git applies the others too), and `fetch.pruneTags` does not
  delete tags of the user's own. The user's own fetch and a pull are refused when a refspec with `+`, or any with
  pruning, writes into local branches (409 `fetch-overwrites-branches`, `FetchTargets`). A bare repository without
  worktrees is left out: there the branches are copies.
- **Fetch** takes a configured remote name or all remotes and otherwise follows the user's config (refspecs,
  `fetch.prune`). **Pull** follows `pull.rebase`, `pull.ff` or `branch.<name>.rebase` when one is set; without them it
  only fast-forwards and a diverged branch is 409 `pull-not-fast-forward`, after which the user chooses a merge or a
  rebase. A merge or rebase that stops with conflicts returns `stoppedIn` and is continued like one started in Burl.
- **A pull does not run `git pull`.** That connects by itself, so it could bring commits that nobody has checked for files
  in the way. Burl fetches, checks what `FETCH_HEAD` names, and then runs what `git pull` runs after its own fetch
  (`PullPlan`): `git merge … FETCH_HEAD`, or `git rebase --onto <upstream> <fork point>`, where the fork point keeps
  commits out that the remote has dropped. The settings mean what they mean in the newest git, also with an older one, and
  an unknown value is refused before the fetch. Two things differ on purpose: a chosen merge or rebase wins over
  `pull.ff=only`, and a pull that would rebase but only has to fast-forward does not need a clean working tree. A fetch
  can take long, so the branch, an operation in progress and `FETCH_HEAD` are looked at again after it.
- **Push** sends exactly one branch with an explicit refspec (`refs/heads/<b>:refs/heads/<b>`, `--porcelain` for
  the result): to its upstream when the upstream has the same name, otherwise only to a remote the user chooses,
  which becomes the upstream (`--set-upstream`), as git's `push.default=simple` would. A rejection is 409
  `push-rejected` with `reason` (`fetch-first`, `non-fast-forward`, `stale-info`, `not-integrated`, `remote-rejected`,
  `other`). Forcing is only `--force-with-lease --force-if-includes`: the remote branch must still be where the last fetch
  saw it, and that commit must have been part of the local branch. git before 2.98 cannot tell the latter while the tracking
  ref has no reflog, as right after a clone, and may refuse; Burl then looks for the commit in the reflog of the local
  branch itself, as newer git does, and forces with `--force-with-lease=refs/heads/<b>:<commit>`. A forced push goes to the
  remote the rejected one went to and sets the upstream like it. The UI offers it only after `non-fast-forward`, the one
  rejection that forcing can get past, and lists the commits that it would delete from the remote (`replaced`). These are
  the ones between the local branch and the tracking ref, which is exact because the lease refuses any other state of the
  remote. Without a commit in common the list is the whole history of the remote branch, and the dialog says so.
- **The first push of a branch** shows what it sends before it does (`GET …/push/preview`, `PushPreview`). It asks no server:
  the state of the remote is that of the last fetch, and the dialog says so, or that nothing was fetched yet. The commits are
  the ones that no branch of the remote has (`rev-list <commit> --not --glob=<fetch refspecs>`), or, when the branch is there
  already, that this one does not have. A branch that was deleted on the server counts until it is pruned here, and the dialog
  says so. The addresses come from `git remote get-url --all`, with and without `--push`, the only forms of `remote`
  in the read allowlist, because a push can go to another address than a fetch (`pushurl`, `pushInsteadOf`) and to several;
  what is known then is that of the fetch address, which the dialog names. Only `refs/remotes/` counts as known, and a branch
  that a negative refspec leaves out is not known. When git cannot list the commits, for example because of a damaged ref,
  the dialog says that and still pushes. `push.followTags` sends tags too, so the dialog names it. The answer carries the commit that was shown: when the branch is
  at another one by then, nothing is pushed (409 `branch-moved`) and the dialog shows the new state. Without the preview
  there is no push from the dialog.
- **Shallow clones** (`git clone --depth`). git takes the oldest commits of such a clone for ones without a parent and
  says nothing. An amended one then has no history, and a forced push of it deletes all earlier commits from the remote; a
  revert of one deletes all of its files; a cherry-pick or rebase applies all of them. Burl reads the list of these
  commits (`shallow` in the git directory) before a write that would replace one or needs its changes, and before a
  forced push, and refuses with 409 `commits-not-downloaded`, which names `git fetch --unshallow`. That does not help a
  branch whose oldest commit was amended in a terminal already, so the refused push names the `git reset --soft` that
  puts the work back on top of the history instead.
- **The branch a question named** is sent with the answer. Every write that moves the current branch works on the one that
  is checked out, which may be another one by the time the user answers "Merge … into main?", chooses "Force push" or
  presses Commit; the host then does nothing and answers 409 `branch-changed`. A commit, "Undo last commit", "Reset" and an
  edit of the history name the commit as well, but that is not enough: right after `git switch --create` two branches are at
  the same one, and the reset asked for on `main` moved the new branch. The name costs nothing, because the write knows
  HEAD already (`HeadPosition`). Only before the first commit it asks git with `symbolic-ref --quiet HEAD`, the only form
  of that command in the read allowlist. git prints `(null)` for a HEAD that points outside of `refs/heads/`; the status
  then has the full name of the ref.
- **Stashes** are addressed by their commit id (404 `stash-not-found` when it is gone), and `git stash apply` takes it.
  git deletes a stash only by its place in the list, and a `git stash` in a terminal shifts the places: a drop that had
  waited for its lock deleted the stash that the terminal had just saved, and `stash pop` can do that as well. So a pop
  is an apply and then a drop, and a drop (`StashList`) lets a program that holds the index finish, finds the place, and
  compares what git says it deleted and the list before and after. A wrong one goes back to the list at once with its
  message, and Burl tries again (409 `stash-not-dropped` when that fails three times, or when a pop has applied the
  stash and cannot delete it). Saving is `stash push [--include-untracked] [--message <text>]`, without `--quiet`, with
  which git does not say why it could not save; the message follows `--message`, so the policy allows it to start with
  `-`. git makes the stash first and then cleans the working tree, and stops there at a file that it cannot remove or
  replace: some files are still changed then, and others are deleted. Burl stashes nothing when it cannot replace one of
  the files (409 `files-held`). When git stops nevertheless (a program uses an untracked directory), Burl says that the
  stash was made (409 `stash-incomplete`) and not that git refused. Applying and popping restore the staged part
  (`--index`) unless the user chose otherwise after 409 `stash-index-conflict`; conflicts leave unmerged files and
  keep a popped stash (`conflicts: true`). A stash applied without its staged part also stays in the list when it has
  staged another version of a file than the folder had (409 `stash-not-dropped`), because that one would be nowhere, and
  when git was not sure where files of a renamed folder belong. That is said after an apply without a drop too.
  Without paths `stash` runs without `--literal-pathspecs`, because it hands its own `:/` pathspec to the commands it
  runs, which literal pathspecs would turn into a file name. git ends a merge, cherry-pick or revert when it cleans
  the whole working tree, and popping the stash does not bring it back, so all changes are not stashed while one waits
  for its commit (409 `operation-not-stashable`).
- **git applies a stash in parts.** git restores untracked files last and stops at one that exists, with the other
  changes applied already; Burl looks first and applies nothing then (409 `stash-files-in-the-way`). git also restores
  them when it refuses the rest because of a file with local changes, and then they were in the way of the next try.
  So a stash with untracked files is refused before git starts (409 `local-changes-in-the-way`) when it writes such a
  file. The staged part comes last, and git finds only then that a file has local changes, or a folder in its place;
  that is 409 `stash-index-conflict` before anything is applied. Before 2.98 git also restores a staged file next to a
  folder of the same name, which leaves an index that it cannot commit, so that is the same answer.
- **Stashes that git cannot apply, or applies with an error.** git also makes stashes that it can never apply: a new
  file that was staged, deleted and replaced by an untracked folder, or the other way round, is in the stash next to
  what replaced it. Burl refuses such a stash too and says how to read its files, with git before 2.34 also one whose
  untracked files are in place of deleted ones. A file with local changes that is
  new in the current branch or index counts only when a rename can bring the stash to it: git takes nothing for
  renamed whose old name is still there. A file whose deletion was staged while it stayed in the folder is in the
  stash twice, and git ends with an error although it has restored it. Older git (before 2.34) ends with the same
  words before it has restored anything, so Burl does not go by them: the stash is applied when each of its files is
  in the folder with its content, or staged as in the stash already. With older git such a stash is refused at once.
  Whatever git ends with, files left in conflict are reported as conflicts.
- **What an editor saves during a stash.** `git stash push` reads the changed files, writes each content until it is
  on the disk, and then sets the files back without another look at them. What an editor saves in between is in no file
  and in no stash. Because every write waits for the disk, that time was 0.2 s with 20 files and 1.2 s with 400. So Burl
  writes the contents first (`hash-object -w --stdin-paths`, `StashedContents`), from 50 files on without a flush of
  each one but with one `syncfs` at the end, and git finds them there. 30 to 60 ms are left, however many files there
  are, nearly all of them for the flushes of the commits and the ref, without which a power cut could take the stash. A
  stash of 400 files takes 0.3 s instead of 1.4. Files with a required filter are left out, because Git LFS would run
  twice. If a content cannot be written ahead, the stash writes it as before.
- **Binary files that `.gitattributes` calls text.** With `* text` or `* eol=lf` git converts line endings in every
  file, an image too; only `text=auto` looks at the content. It stores each CR LF as LF, or writes LF as CR LF later,
  warns on its standard error and ends with success. A stash and a pop damaged an image for good that way: 5443 bytes
  became 5391, and nobody said a word. So Burl looks for such files before it stashes, and before a merge, rebase or
  pull that may put changes aside (`BinaryAsText`), and does nothing when there is one (409 `binary-as-text`). Staging
  leaves the file in the folder as it is, so it is not refused, but when it is done an error names the files that the
  index has with other bytes (409 `staged-otherwise`). An applied stash is compared with the files afterwards, because
  the attributes may be others than when it was made, for example on another branch. A binary file whose line feeds git
  converted then keeps the stash in the list, also after a pop (409 `binary-as-text` again); one that git merged is not
  damaged. The stash also stays when a file has other line endings that git does not see, when a file of the stash is
  not in the folder, which happens to git 2.30 in a sparse checkout, and when the comparison fails (409
  `stash-not-dropped`). A new `.gitattributes` that goes into the stash comes back last, so the others have to be safe
  without it as well. The messages say which line to add: `*.png -text`. A file is binary when git's own rule for
  `text=auto` says so, except that a carriage return alone does not count, because that is a text with damaged line
  endings. The changed files are read first, and `check-attr` runs only when one of them is binary. Staging starts from
  git's warnings and costs nothing without them; where `core.safecrlf=false` hides them, Burl turns them on for the
  command. With `core.safecrlf=true` git refuses itself. Texts with mixed line endings are not reported: to convert them
  is what the attribute is for. Left out are files that a filter changes first, such as Git LFS, and texts in UTF-16 or
  UTF-32 with a `working-tree-encoding`.
- **Binary files in changes that git puts aside.** An automatic stash comes back with the attributes and settings of
  that moment, for example with those of the pulled commits, and under the names that the files have there. git deletes
  its copy then. The attributes are those that git has merged, and nothing short of the merge itself can tell them. So
  `ReturningChanges` says what counts only where one side alone changes `.gitattributes`, and Burl refuses a merge,
  rebase, pull, continue, skip, abort or commit that would damage a binary file by it (409 `binary-as-text`). In all
  other cases it goes on, because to refuse everything that is not certain also refused the pull right after the user
  had committed the line that Burl asks for. For them, for git before 2.43, which cannot read the attributes of a
  commit, and for what a hook or another program writes meanwhile, Burl compares the files with the stash when git says
  `Applied autostash`, also those that were renamed. When git has converted one, Burl adds the stash to the list and
  says so (409 `binary-as-text`), and also when a file is not there or the comparison fails (409 `changes-put-aside`):
  the write is done then, so it must not look like a failure of it. Known limits, where the damage is found only
  afterwards: an abort while a `.gitattributes` that git does not track calls the files text and the operation or the
  changes contain another one, and a partial clone that does not have the `.gitattributes` of the other side yet. The
  line for these cases goes to the end of `.git/info/attributes`, because that counts more than every `.gitattributes`
  that git may check out; in a linked worktree and in a submodule `.git` is a file, so the message names the whole path.
- **Files that are always changed.** The repository can have a file in another form than `.gitattributes` asks for: a text
  with CR LF under `* text`, a file that Git LFS should have, one from before a filter or an encoding was set. git takes
  such a file for changed as soon as it has written it, and it does not overwrite a changed file, so a stash with one of
  them is never applied, not even in part: the changes were stuck in the list, and git only said to commit or stash the
  changes first. `AlwaysChanged` looks for such files before a stash and before a merge, rebase, pull or history edit that
  may put changes aside, and nothing is done when there is one (409 `always-changed`, which says to commit it first). Line
  endings and Git LFS pointers are read from the contents; for other filters, encodings and `$Id$` git converts the
  content once there and back (`cat-file --filters`, `hash-object --path`). `text=auto` is no problem, because git keeps
  the CR LF of a file that has them; only when the file has a filter as well, Burl cannot tell which of the two takes them
  away, and counts it. A stash from before, or one that git made on the command line, can be applied after
  such files are committed, without conflicts in every line, because Burl sets `merge.renormalize` for it. The attributes
  are those of the working tree, unless the stash takes a `.gitattributes` too: a new one that stays in the folder counts
  for git as soon as the stash is made. A stash of some files with a `.gitattributes` among them is refused when that
  would change the others (409 `path-not-stashable`): git writes them with the attributes that it takes away. The same
  answer comes when a changed `.gitattributes` stays in the folder and is not staged: git stores the files by it, but
  brings them back by the one of the index. Not found: contents over 256 MB, and with git before 2.43 a change of
  `.gitattributes` in the same stash.
  Discarding such a file succeeds but leaves it in the list of changes, so the bar that offers to undo names it and says why.
- **Files that a filter stores without a part.** A `clean` filter can leave out the results of a notebook (`nbstripout`) or a
  password. git then takes a file whose results alone changed for unchanged and leaves it alone, but a stash of a file with
  other changes brings it back without them, and git does not say so. Before a stash Burl stores the contents of the changed
  files that have a filter, lets git convert them back (`cat-file --filters`) and compares them with the files, line endings
  aside (`FilteredAway`). When one differs, nothing is done (409 `filtered-away`); the user can stash anyway
  (`evenIfFiltered`). Where git would put changes aside itself, for a merge or a rebase, Burl does not ask but says to stash
  or commit first. Git LFS is left out, because it brings back what it stored. The contents are compared while git writes
  them, so their size does not matter. A switch or a rebase replaces committed files without that part, as in every git:
  the filter says that it does not count.
- **Files that come back before their `.gitattributes`.** git stores all files of a stash by the `.gitattributes` of the
  folder. Since 2.34 it brings the tracked files back first and the untracked ones after them, so a new `.gitattributes`
  that is not staged came too late: a file for which it names a filter, Git LFS or a `working-tree-encoding` was left as
  the repository stores it, encrypted, as a pointer or in UTF-8, and the stash was gone. Burl asks `check-attr` for the
  attributes of the folder and, with `--cached`, for those of the index, which are the ones that count then. When the
  filter or the encoding of a file differs, nothing is stashed (409 `path-not-stashable`), and staging `.gitattributes` is
  enough to go on. Git before 2.34 may do it the other way round, so there an untracked file is refused beside a changed
  `.gitattributes` until that is committed. Line endings alone are no reason: a text can come back with LF where the new
  attributes ask for CR LF, which is no change to git, and the next checkout of the file writes them as asked.
- **The staged part of a stash.** `stash.index` makes git restore the index of every stash, and when that has conflicts it
  applies nothing. The user chooses in Burl whether to restore it, so without that choice Burl turns the setting off.
  Git before 2.98 takes everything out of the index before it restores the staged part, and then refuses the stash, because
  the index is not as it was. Everything was unstaged then, and a staged version that differs from the file was nowhere. So
  with such a git Burl does not start while anything else is staged (409 `stash-index-conflict`) and offers to apply the
  stash without staging. The same answer comes when that git refuses because the staged part has a new `.gitattributes`.
- **Repositories inside a repository.** `git add` of a folder that is a repository of its own stores only the id of its
  commit, prints a warning and ends with success; whoever clones the outer repository gets an empty folder. Burl says so
  when the staging is done (409 `staged-otherwise`), unless `.gitmodules` has the folder, and explains both ways out: move
  its `.git` away, or make it a submodule. git puts nothing of such a folder into a stash. Before, a stash of only that
  folder was empty and reported as made; now it is refused (409 `path-not-stashable`). A stash of all changes, or of a
  folder around it, takes the others and leaves the repository in the list of changes. git gets the names of the changed
  files then instead of the folder, because it stops half way at a repository without commits. Discarding never deletes one.
- **Files whose names are the same here.** A repository from Linux can have `A.txt` and `a.txt`. On a disk that does not tell
  upper and lower case apart they are one file: git shows the content of one as a change of the other, and `git add`
  stores it there without a word. So before staging on such a disk (`.GIT` exists) Burl looks for names in the index that
  differ only in letter case and are one file, leaves those out, stages the rest and says so (409 `staged-otherwise`); lines
  of such a file are not staged at all. Staging that the file is deleted works. The checksum at the end of the index says
  whether the names have to be read again.
- **Files renamed only in letter case.** On such a disk git finds a tracked `École.md` also when it was renamed to
  `école.md`, and shows the new name as another, untracked file. `core.ignoreCase` should prevent that, but git compares
  only the letters A to Z, and the setting is missing in a repository from Linux and turned off by people who want to see
  such a rename. Then `git add` stores the one file under both names, deleting the "new" file deletes the tracked one, and
  a stash with untracked files has it twice and cannot be applied. So Burl compares the new names with those of the index
  (`RenamedInCase`), only when the setting or a letter outside of A to Z makes it necessary. It leaves such a file out when
  staging (409 `staged-otherwise`, with the command that makes a rename of it), and refuses to discard it, unless the
  tracked name is discarded too, or to stash it (409 `renamed-in-case`). A rename that is staged cannot be put aside
  either, by a stash or by a merge or rebase that may do so itself, whatever the setting is: git writes the old name
  again, which is the same file, and then either stops half way or keeps both names. A stash with such a rename, made in a
  terminal, is applied only together with its staged part.
- **Staged files in other letter case.** With `core.ignoreCase` git takes a tracked `Read.md` for the `read.md` that a
  switch, merge or stash brings, and replaces it when it has the staged content, which is in no commit. `FilesInTheWay`
  looks for such files among the staged ones and refuses (409 `files-in-the-way`). A committed file does not stop anything.
- **Links that are text files here.** Git for Windows mostly works with `core.symlinks=false`: a link of the repository is a
  text file with the path that it leads to, and `git add` stores whatever the file has as that path. A text typed into
  `CLAUDE.md`, a link to `AGENTS.md`, or just a line end that an editor adds, becomes a link that leads nowhere on other
  computers; with more than 4,095 bytes a clone on Linux fails. So Burl leaves out such a file when its new content is
  empty, too long or has a line end, and says how to keep the link or to make an ordinary file of it (409
  `staged-otherwise`). A content that can be a path is staged, also when nothing is there: a link may lead anywhere.
- **Stashing some files** passes their paths like staging does, always with `--include-untracked`. git then checks the
  paths only after it created the stash, so Burl first refuses (409 `path-not-stashable`) a staged deletion, a staged
  new file missing from the working tree and a path that is gone; git would leave a stash that may not apply. git
  copies what is staged in other files into such a stash too, which the dialog says.
- **Merge and rebase** start from a branch, tag or commit as `merge --no-edit --no-stat <rev>` (git's message, the user's
  `merge.ff`) or `rebase <rev>`, after `rev-parse --verify`; another operation in progress is 409
  `operation-in-progress`. Exit code 1 with unmerged files is a stop, not a failure: the result's `stoppedIn` names
  the operation. A stop without unmerged files (a hook failed, an untracked file is in the way, a squash leaves no
  changes) is 409 `operation-stopped` with git's output, because nothing in the working tree would say why. In both
  cases `GET …/operation` reads the state from git's own files (`MERGE_HEAD`, `MERGE_MSG` without comment lines,
  `rebase-merge/` or `rebase-apply/` with the branch, onto, step and `REBASE_HEAD`). A merge ends with a normal commit,
  which git makes a merge commit; the message box starts from `MERGE_MSG`. A rebase continues (`rebase --continue`,
  refused with 409 `conflicts-unresolved` while `ls-files --unmerged` lists paths), skips the stopped commit
  (`rebase --skip`) or aborts; a merge aborts with `merge --abort`. Continuing passes `-c core.editor=true`, so each
  commit keeps its message and no editor starts, and the runner removes inherited `GIT_EDITOR`/`GIT_SEQUENCE_EDITOR`,
  which would override it.
- **Skip and Abort ask first**, because they take away what is not committed: the conflicts resolved so far and, in a
  rebase, which resets every tracked file, also changes of files without a conflict. The question names those files. A merge,
  cherry-pick and revert leave them alone.
- **What they replace is copied first**, and so is a conflicted file before it is replaced with one side: into the same
  store as discarded files, with the same limits, undo and list (**Restore discarded changes…**). The copies are of all
  tracked files with a conflict or a change; when git is done, those of the files it left alone are deleted again. A file
  staged exactly as in the commit being applied is not copied: git staged it, and the commit has it. A merge of
  thousands of files would otherwise push the copies of real work out of the store. When the copies would be too large,
  nothing is done and the user is asked to go on without undo. The copies are of the files on the disk: an older version
  that is only staged is not among them. A file that was deleted after it was staged has no copy at all, so skip and abort
  are refused then (409 `files-in-the-way`), like unstaging it, unless the commit being applied has the same content. That
  goes for a file marked with `update-index` too, whose deletion git does not show, but not for one outside of a sparse
  checkout: git itself stages merged files there without writing them.
- **Continue, skip and abort name the operation and the commit** the banner showed (`SeenOperation`), and the host does
  nothing when it has stopped at another commit since, or when it is over and another operation is in progress (409
  `operation-moved-on`): "Abort the merge?" must not take back a rebase that a terminal has started meanwhile. A commit
  names them too: it would end a merge that the terminal has just started, or give an ordinary commit the message of a
  merge that is over. After a step the buttons work again before the new state is read, so a second click could leave
  out a commit nobody saw. The second click of a double click is ignored there and at "Undo last commit": these buttons
  act on the next commit each time.
- **Repository formats.** With the reftable format, the default from git 3.0 on, `CHERRY_PICK_HEAD`, `REVERT_HEAD` and
  `REBASE_HEAD` are refs in tables instead of files. A `reftable` directory in the git directory tells, and Burl then
  lists them with `for-each-ref --include-root-refs`. It takes no branch of the same name for one, and does not leave out
  one whose commit is unreadable: that must not pass for "nothing is in progress". Everything else reads refs through git
  anyway. CI runs the .NET tests a second time with `GIT_DEFAULT_REF_FORMAT=reftable` and `GIT_DEFAULT_HASH=sha256`.
- **Bare repositories.** `safe.bareRepository=explicit`, the default from git 3.0 on, makes git refuse one because its
  config may name programs. Burl passes `safe.bareRepository=all`, as it runs such programs only in a trusted
  repository; a write passes it only in a bare repository, because hooks inherit it. `--git-dir` would also switch
  off the check of who owns the repository.
- **Conflicts are resolved in a merge view** in the Changes view: HEAD's version, the working-tree file and the
  incoming version side by side. Both sides come from the index (`:2:` and `:3:`, read as `conflict:head` and
  `conflict:incoming`), so they are the versions git merged. The middle is the working-tree file with git's conflict
  markers, in the same edit buffer as any other edit: a merge started elsewhere, half resolved or edited in another
  program opens as it is, and nothing is written until it is saved. The conflicts are found in the text again after
  every edit; a block without all of its markers is text. Lines of the versions can look like markers, such as the
  underline of a title of seven letters or an example of a conflict in a document. Then git's own markers are those that
  leave the lines of both versions between them, together with the lines before and after the conflict. When none or
  more than one choice does, because the conflict was edited, its sides cannot be taken and the buttons say why. The
  gutters compare a side with the text in which every conflict has that side's lines, so git's hunks are only the other
  side's clean changes and the user's edits; the conflicts are put between them afterwards. A file that is not text or
  has undecodable bytes is shown as HEAD → working tree, which is also there on request. A file that one side deleted is
  shown as the common ancestor (`:1:`, `conflict:base`) → working tree, so the diff is what the other side changed, and
  a bar says which side did what and offers to keep the file or accept the deletion.
- **Editing the history** is one interactive rebase whose steps the user prepares in Burl. The request names every
  commit from the oldest edited one to HEAD, checked against `log --first-parent`: they must be the end of the branch
  as it is now, without a merge and at most 200. The commits before the first change are left out of the rebase and keep
  their ids; only those that change count for the question about pushed commits (409 `commit-published`). The command is
  `rebase --interactive --no-autosquash --empty=drop <onto>` (or `--root`) with `sequence.editor` set to `cp '<file>'`,
  so git gets Burl's list in place of its own, and `core.editor=true`. No message goes through an editor, which would
  drop lines starting with `#`: a new message is a commit without changes from `commit-tree`, and `fixup -C` takes the
  message over (git 2.32; with an older one messages cannot be changed, the rest works). That commit has the form of
  `commit --fixup=amend:`, a subject that git removes before the message, because git would remove the first line of a
  message that starts with `amend!`. When something is squashed or gets a new message, the option is `--empty=keep`: git
  does both to HEAD, and if the commit meant left the branch because its changes are there already, HEAD is the one before. A
  conflict stops the edit like any other rebase. The history cannot start with a commit that changes files of the ones
  before it (422 `history-not-editable`): git resolves such a conflict only on top of an empty commit without a message,
  which then stays.
- **Steps stay with the commit they are for.** When nothing is left of the commit that a rebase stopped at, because it is
  skipped or resolved so, git applies the `fixup` and `squash` steps after it to the commit before, even to one that the
  rebase does not contain. Before such a step Burl changes the rest of the list (`rebase --edit-todo`): the first commit
  with changes becomes a commit of its own and new messages for the missing one are left out. A `fixup -C` with changes,
  which only a rebase started elsewhere can have, is refused. A commit that the user made by hand at the stop is what the
  steps are for, and the list stays.
- **A rebase that stopped keeps whole messages**, also lines starting with `#` (`#12 Fix …`) and text below a line that
  looks like git's scissors line. `rebase --continue` cleans the message as if an editor had been open, and a message
  without other lines stops the rebase for good. So `core.editor` is a shell function that puts the commit's own message in
  place of the one git prepared; at an `edit` step, where the commit is made already, it is that of HEAD, and for a commit
  that others are squashed into without their messages the one git keeps
  in `rebase-merge/message-fixup`. Only a message that git has to put together (`squash`, `fixup -C`, `--signoff`) loses its
  comments by git's own rule; one of a later `reword` step stays as it is. When the last of several squashed commits is skipped, git cleans the message without an
  editor; Burl then adds a `fixup -C` step with the message (git 2.32). A rebase, a pull and a history edit run with
  `commit.cleanup=scissors`, so the names of the conflicted files are below a scissors line and the messages of the commits
  that follow keep their lines. That setting also removes repeated blank lines and spaces at the ends of lines from the
  messages of rebased commits, as `git commit` does. A stopped cherry-pick or revert offers the message without git's
  list of conflicts, with all lines of its own. A revert always gets the usual title (`revert.reference=false`), because
  git's other form is a placeholder for an editor.
- **The committer is checked first** (`git var GIT_COMMITTER_IDENT`) by a merge, rebase, history edit, cherry-pick and
  revert. Without `user.name` or `user.email` git fails only at the first commit and leaves its changes staged, or a rebase
  stopped at its first step.
- **Marking a conflicted file as resolved** stages it; files that still have lines starting with `<<<<<<< ` or
  `>>>>>>> ` are listed first and need a second confirmation. `checkout --ours`/`--theirs -- <paths>` replaces a
  conflicted file with one side (in a rebase, HEAD is the commit being built on and the incoming side the commit being
  applied); the file stays conflicted until it is marked as resolved. The version of a side that has none is no file: git
  refuses that, so Burl deletes the file from the working tree. Submodules are refused (422), because git would change
  nothing without saying so. A commit while files are conflicted is 409 `conflicts-unresolved`.
- **Unsaved edits** are saved or dropped before any write that changes the working tree (switch, checkout, pull,
  stash, apply, pop, merge, rebase, continue, skip, abort), with the same prompt as closing a tab.
- **`-c diff.autoRefreshIndex=false` is a global argument.** Porcelain `git diff` rewrites `.git/index` when it finds
  files whose stat data is stale but whose content is unchanged, and it does so even with `--no-optional-locks`.
  With the option off, the index is never written and the content of a diff is the same, but `--name-status` lists
  those files as modified. Burl drops them from the list of changed files: `git status` reads the files, and one it
  finds equal to the index differs from a revision only when its index entry does.
  Tests prove for every read command that a stale index stays byte-identical, with a control showing plain git writes it.
- **Paths are literal.** `--literal-pathspecs` is passed to every subcommand that takes pathspecs and inherited
  `GIT_*_PATHSPECS` variables are removed: every path Burl passes names a file or directory, so a name with `*`, `[`
  or a leading `:(` is matched as written and never as a pattern or pathspec magic. `check-ignore` takes plain path
  names (never pathspecs) and rejects the option, so it runs without it.
- **Names stay as git printed them.** A backslash is a separator only on Windows. On Linux it is a character of the name,
  so `a\b` and `a/b` are two files.
- **Lists in the body.** Reads that take a list of paths or refs (`diff/files`, `refs/tracking`, `conflicts/markers`) are
  POST requests with a JSON body: a long list does not fit in a URL.
- **Long paths on Windows.** `-c core.longpaths=true` is a global argument on Windows, so git reads working trees with
  paths over 260 characters; it changes how files are accessed, not what is written.
- **Executable files on Windows.** Git on Windows sees no file as executable. A repository that git on Linux made (in
  WSL, or copied) says `core.fileMode=true` in its config, so there each script looks changed, and staging it with other
  changes would take the executable bit away for everyone. `-c core.fileMode=false` is a global argument on Windows: git
  then keeps the mode the repository has. So a mode that WSL changed is not shown on Windows, also not with
  `core.WSLCompat`. A repository opened over SSH uses git on Linux and is read with its own setting.
- **Reserved names on Windows.** Windows takes a device for names such as `nul` and `aux.c`, and drops dots and spaces at
  the end of a name. WSL and other programs do create such files, and git lists them. `RepositoryPath` then returns the
  location with the `\\?\` prefix, which names exactly that file; without it, discarding `a.` would delete `a`.
- **One working tree for Windows and WSL.** The index records each file's inode, owner and change time. Git on Windows
  has no inode and owner and takes the creation time as the change time, so an index written by git in WSL matches no
  file, and the other way round. Every read of Burl then hashes the whole working tree again (reads never write the
  index), and a commit, switch, stash or reset replaces all entries, after which git in WSL reads every file through
  the slow `/mnt` mount. `core.checkStat=minimal` in the repository's config ends that: both compare only the size and
  the modification time. Burl does not pass it with `-c`, because it is safe only when every git of the repository uses
  it. A file changed in the second the index was written, to the same size, is marked for a later comparison only by a
  git that finds its other data equal; a git with the default rules leaves it unmarked, and one with `minimal` then
  takes it for unchanged.
- **Offering `core.checkStat=minimal`.** The first entry of the index tells which system's git wrote it: git on Windows
  records no device and no inode, git elsewhere both. An index of the other system marks the repository as shared until
  Burl ends, because the next write of this system's git replaces the traces. Burl then offers the setting while the
  repository's own config leaves it unset, and not again once the user declined. Before it is set, a changed file that
  only the default rules find gets the current modification time, so no change made earlier is hidden.
- **Stopping git.** Cancellation, the timeout or a failing output reader end the process tree, which closes every
  pipe; the first failure is reported, not the follow-up errors of the other pipes. A read is killed at once. A write
  first gets SIGTERM, on which git removes its lock files, and whatever still runs after 5 s is killed; the processes
  are found through `/proc` and named by id and start time. Windows has no such signal for a process without a
  console, so there a stopped write is killed at once and can leave `index.lock`. `Process.Kill(entireProcessTree)`
  is only the fallback: it reads every process of the computer and took 110 ms of processor time for each cancelled
  request. On Linux the children come from `/proc/<pid>/task/<tid>/children`, on Windows from a process snapshot.
- **Tests isolate git from the machine.** An assembly fixture points `GIT_CONFIG_GLOBAL` at an empty file and sets
  `GIT_CONFIG_NOSYSTEM=1`, so the developer's or the CI image's config (identity, signing, `core.autocrlf`) does not
  change results. `tests/Burl.Testing` builds repositories with plain git and a fictional identity.
- **Tests start git as rarely as they can.** Starting git takes about 1 ms on Linux and 40 ms on Windows, so its starts
  decide how long the tests take there. `git init` runs once per initial branch and its result is copied. A class whose
  tests need the same larger repository builds it once in a class fixture and gives every test a copy
  (`TestRepository.Copy`), so tests still cannot affect each other. The browser tests do the same per worker.
- **New repositories are created outside every repository.** `clone` and `init` have no repository whose trust could be
  asked, so they run through `RepositoryCreator` instead of `RepositoryWriter`, with the same command check. git runs in
  the root directory of the target's drive, so the config of a repository around the target never applies. Only network
  URLs and existing absolute paths are cloned: `ext::` and other helper transports would run a program. Submodules are not
  cloned, because their URLs come from the cloned repository.
- **A cancelled clone leaves nothing.** The target must be empty or not exist, so everything in it was written by the clone
  and is removed when it is cancelled or takes too long. One repository is created in a folder at a time, and closing Burl
  waits for that clean-up. Credentials in a URL are left out of the log.
- **The start page opens what was created** like any other folder, with the usual question about trust.

## Git settings

The page `/git-settings` shows and changes the user's git config, or with `?repo=` what holds in an open repository
(`GitSettingsService`, `/api/git-settings` and `/api/repos/{id}/git-settings`).

- **An allowlist says what Burl writes** (`EditableSettings`). A setting is on it only when none of its values names a program or
  makes git read the repository in another way. With signing git runs the gpg or ssh-keygen that is installed. `core.bare`,
  `core.ignoreCase`, `extensions.*`, aliases, hooks, editors and credential helpers are shown only. Every version of git gets just
  the settings and values that it knows, because an older one ends with an error at some of the newer ones.
- **git edits the file, but a copy of it.** `git config --file=<copy>` changes one key in Burl's state directory, and the settings of
  the copy are compared with those of before: the same keys and values in the same order, except for the one. Only then does the
  content of the copy take the place of the file, under `<file>.lock` like git does it and with the rights of the file. Its symbolic
  links stay. After that git lists everything it reads once more, and when anything is different from what was predicted
  (`SettingsPrediction`), the earlier file comes back. When it cannot come back, the error names the copy that Burl has kept (409
  `git-setting-not-checked`).
- **A change for all repositories and the writes in any of them do not mix.** A write reads the settings once, checks with them
  what git is going to do, and git reads them again for each command: with `core.autocrlf` changed during a pull, git converted
  a binary file that the check had let through. So the change waits up to 5 seconds until no write and no save runs, and is
  refused when there is one all the time. While it changes the file, none starts (`SettingsHold`). Another program can still
  change the file at any time; a pull therefore reads the config again after the transfer, before it looks at the files.
- **What would have no effect is refused.** git reads an included file in the place of the line that includes it, and the last
  value holds. When a later file has the setting, nothing is written and the message names that file (409
  `git-setting-not-changed`), also when the value is in the changed file already. So does a key with several values in one
  file, a file that only another user may write, one that has changed in the meantime, and one that git could not read any more
  after the change.
- **Some settings hold only where nothing stronger is set.** git takes `branch.<name>.rebase` instead of `pull.rebase`, and
  `remote.<name>.prune` instead of `fetch.prune`. The change is made, and the row names those that count more (`strongerThan`).
- **Undo brings the file back byte for byte**, only while it is exactly what Burl has written (409 `git-settings-not-undone`). The
  earlier files stay in the state directory for 30 days, readable for the user alone, since a config can contain passwords.
- **git drops a comment on the line that it changes.** The notice after the change shows it, and Undo brings it back.
- **The user's file is the one of `git config --global`:** `GIT_CONFIG_GLOBAL` (git 2.32), `~/.gitconfig`, or the one in
  `XDG_CONFIG_HOME` when only that exists (`UserConfigFile`). On Windows the home directory is looked for in the order of Git for
  Windows, and `%APPDATA%\Git\config` comes before the one in `~/.config`.
- **What can be a secret is not shown** (`SettingsSecrets`). The host leaves out logins in front of the name of a server, values of
  keys such as `http.extraHeader` or `*.pass`, and values that look like a login or a token. Of a command it shows only the program,
  unless the rest is one of a few usual words, because a password can be any of its arguments. Programs may keep a password under
  a name that nobody can know, so the list hides too much rather than too little, but it is no proof that a config has no secrets.
- **`core.fsync` has one value to choose, `all`.** Without it git in a terminal does not wait until the refs and the index are on the
  disk. Burl's own commands do that by themselves while the setting is not there, and keep to it when it is.
- **A new value is written with Save.** To choose it in a list or to leave a field writes nothing, unlike in Burl's own settings,
  because git in other programs follows it at once.
- **Open repositories follow.** The user's config is not watched. A new `diff.algorithm` for all repositories makes the registry open
  the local ones again before their next use; the other settings are read by the commands that need them. A write or a read that
  has begun goes on with the repository as it was opened before, also when its tab is closed.
- **A repository on a server** is shown with the settings of the server, and Burl changes none of them.

## Remote repositories over SSH

- **The system `ssh`, not a library.** `SshGitRunner` runs every git command as
  `ssh -T -o BatchMode=yes -o ConnectTimeout=15 -o ServerAliveInterval=5 [-p <port>] -- [user@]host '<command>'`, so the user's
  `~/.ssh/config`, keys, agent (also the Windows OpenSSH agent) and known hosts apply, and ssh never prompts:
  `BatchMode` turns a password or host-key question into a failure. `--` ends ssh's options before the destination,
  and user and host names are checked so that none starts with `-`.
- **One POSIX command line.** ssh hands the command to the remote login shell, which must be POSIX-compatible (sh,
  dash, bash, zsh, ksh). The command removes the same inherited variables as a local run, exports the same ones,
  changes to the repository (`~` and `~/…` become `"$HOME"`) and `exec`s git with the arguments of
  `GitCommandLine`, every one in single quotes. Both runners share `GitProcessRunner` (policies, streams, timeouts,
  stopping), so the read-only and write allowlists apply unchanged.
- **Failures.** ssh's exit code 255 becomes `SshConnectionException` with the reason (keys refused, unknown or
  changed host key, no connection) and ssh's output; a shell that finds no git (127) is reported as git missing on
  the server.
- **Connection sharing (Linux).** The first command to a server starts a master connection in the background
  (`ControlMaster=yes`, `ControlPersist=10m`, socket in `$XDG_RUNTIME_DIR/burl-ssh`); commands use it with
  `ControlMaster=no` and connect on their own while it is not there. Commands never become the master themselves: a
  persisting master keeps the standard error of the process that started it, so reading that command's errors to the
  end would wait for the master. Burl closes the masters it started (`-O exit`) when it exits. The Windows OpenSSH
  client cannot share connections. ssh fails with a `ControlPath` that is too long for a Unix socket, so with such a
  directory the connections are not shared either.
- **Ready connections.** A login takes many round trips and a session on a shared connection one, so Burl keeps a few
  connections per server that wait for a command (`Burl:Ssh:ReadyConnections`: 4 on Windows, 3 sessions of the shared
  connection on Linux, where a server allows 10 by default). The login shell prints a marker, reads one line and runs it
  with `eval`; the line is the same command that a connection of its own would get. A used connection is replaced in the
  background, so the number of logins stays the same. While none is ready a command connects itself, which also reports
  why a server cannot be reached; after a refused login no connection is prepared for 30 seconds.
- **Lost connections.** A computer that slept or changed its network keeps a connection that never answers and never
  fails, and a shared one would block every later command. ssh asks a silent server for a sign of life every
  `Burl:Ssh:KeepAliveInterval` (5 s) and gives up after three questions; the next command connects again, and the next
  successful poll refreshes the views.
- **After sleep** no command waits for those questions: when the time of day moved on by more than 15 s between two ticks
  of a timer (`SleepWatch`), the connections that wait for a command and the `cat-file` sessions end, and the shared
  connection is told to end after its last command (`-O stop`), because a command that still runs may finish. The clocks of
  the operating systems differ in whether they count sleep, so only the time of day tells.
- **Few round trips.** On a server a command costs at least a round trip, so questions that do not depend on each other
  are asked at once: the location and the config at opening, the status and the operation in progress, both parts of a
  poll, the refs and the first page of the history, a working-tree file and its encoding attribute. The polls compare
  the whole config that applies on the server, so `diff.algorithm` is not asked for again with every diff.
- **Repositories on servers are read-only.** Opening `[user@]host:path` or `ssh://[user@]host[:port]/path` runs
  `rev-parse` on the server; the repository is identified by its canonical `ssh://` URL in tabs, the recent and
  saved lists, favourites and the trust store. `RepositoryWriter` refuses every write (409 `remote-read-only`), and
  opening a file or folder in a local program is refused (409 `not-on-this-computer`); the UI hides those actions.
  The trust decision applies as locally: untrusted, the programs in the repository's config are neutralised.
- **Files outside git's output** (operation markers, LFS objects, working-tree files with their symbolic links) are
  read through `IRepositoryFiles`: the disk for a local repository, fixed POSIX commands (`test`, `wc -c`, `cat`,
  `readlink`) over ssh for a server, with every path quoted. A working-tree path must resolve (`cd -P`, `pwd -P`)
  inside the working tree and outside `.git`, as locally.
- **Live updates by polling.** A server sends no file-system events, so `PollingRepositoryWatcher` runs `git status`
  and `git for-each-ref` while a view of the repository is subscribed, and reports the parts whose output changed. The
  pause between two polls is `Burl:Watcher:PollInterval` (3 s), or as long as the last poll took when that is more: a
  server whose `git status` is slow would otherwise run it without a break. After a connection that failed it is always
  the interval, because the server did no work. A failed poll never ends the watching: the
  first of an outage is logged, and the next successful one reports everything.
- **Tests** run ssh's stand-in `tests/Burl.FakeSsh`, which records the arguments and runs the remote command with a
  local POSIX sh (Git for Windows' sh on Windows), so quoting is tested through a real shell. The tests that open a
  repository on the stand-in server skip on Windows, where git reports Windows paths that a POSIX server never has.

## Partial clones

- **git 2.44 or newer is required for partial clones.** In a repository with a promisor remote, every read of a missing
  object downloads it, `cat-file --batch-check` included, and `-c remote.<name>.promisor=false` does not prevent that.
  Only `GIT_NO_LAZY_FETCH=1` (git 2.44) makes reads fail instead. With an older git, Burl refuses to open a partial
  clone rather than risk writing to it; missing blobs are shown as "not downloaded".
- **Writes download what they need, before they start.** Without the contents of the other commit a write cannot work,
  and git asks for them late: `switch`, `reset --keep` and `rebase` delete the files that the target does not have first,
  so without a connection they stop with those files gone. `MissingContents` takes the object ids from the changes that
  the other checks of the write read anyway, looks with `cat-file --batch-check` which are missing, and downloads them all
  with the `fetch` that git itself uses for it. When that fails, nothing is done (409 `contents-not-downloaded`). A discard,
  a stash and an abort do the same for the contents they bring back. The remotes and their programs count for the trust
  check like in every fetch.
- **Old contents too.** A merge, rebase, cherry-pick, revert or stash also needs the contents before the changes, and a
  cherry-pick and a revert read them again for the summary they print after the commit: without a connection they end with
  an error although the commit is made. A merge and a rebase print a summary of all files too, so both run with `--no-stat`,
  which also makes a merge of 5,000 files 40 % faster.
- **Files outside of a sparse checkout are left out**, as git does, or a switch in a large repository would download all of
  it. `sparse-checkout check-rules` (git 2.41) tells them; with an older git everything is downloaded. A merge or rebase
  writes them too when they conflict, and git compares contents to find renames. So such a file is left out there only when
  our side did not touch it and has deleted nothing, and theirs did not delete a file that ours changed. Required
  filters and what they download follow the same rule.

## Untrusted repositories

- **Detection** reads `git config --list --show-scope --show-origin -z` (reading config runs nothing) and keeps
  repository-local (`local`, `worktree`, and files they include) variables that run programs in the operations Burl
  uses: `core.fsmonitor` (unless boolean), `diff.external`, `diff.<driver>.textconv|command`,
  `filter.<name>.clean|smudge|process`, `gpg.program`, `gpg.<format>.program`, `core.sshCommand`,
  `credential[.<url>].helper`.
- **Writes use an allowlist.** Many settings make a write run a program and new git versions add more, so
  `HarmlessSettings` names the repository-local settings that cannot; every other one is listed in
  `WriteCommandSettings` and keeps writes off until the repository is trusted. Some are harmless only with certain
  values: a remote URL must use a network protocol, a branch must name a configured remote, `pull.rebase` must not be
  interactive. Names with a hyphen under `branch.<name>` and `remote.<name>` are metadata of other tools, because git's
  own variables have none. The commands of merge and diff tools are harmless: only `git mergetool` and `git difftool`
  run them, and Burl runs neither.
- **The repository of the commands decides.** Its git directory, hooks and config are asked for in the directory where
  Burl runs git, not in the one that was opened: through a link git's relative answers lead elsewhere, and
  `core.worktree` may name the working tree of another repository.
- **More than config** can run programs in a write, and is listed the same way: the hooks git would run from the
  repository's `hooks` directory (known hook names; executable ones outside Windows) or a repository-local
  `core.hooksPath`; every line of `rebase-merge/git-rebase-todo` that is not one of git's own steps (`exec`); and
  `submodule.recurse` of any scope in a repository with submodules, whose own config a checkout would then use (a second
  barrier, because Burl's writes turn the setting off). Hooks in a `core.hooksPath` from the user's global or system
  config are the user's own. None of this restricts reads, which never run it.
- **Neutralising** adds `-c` overrides to every invocation through a per-repository runner: `core.fsmonitor=false`,
  empty filter commands plus `filter.<name>.required=false` (a required filter without a command is otherwise an
  error), empty `gpg.program` (signature status then shows as unverifiable). Diff drivers need nothing: every diff,
  show, log, blame and `stash list` (a `log -g`, the flags placed after `list`) runs with
  `--no-ext-diff --no-textconv`.
- **Submodules.** Detection reads the superproject's config only, and `-c` overrides do not reach the git that
  `status` and `diff` start inside a submodule work tree, where the submodule's own config (in
  `.git/modules/<name>/config`) applies. Every `status` and `diff` therefore runs with `--ignore-submodules=dirty`,
  added by the runner and refused from callers: submodule commits are still compared, but Burl does not show
  modified or untracked content inside a submodule. A submodule is examined under its own trust decision when it is
  opened as a repository.
- **A decision belongs to the config it was made for.** Before every request about a local repository, the files that
  locate it and hold its config (`.git`, `commondir`, `config`, `config.worktree`) are compared with those at opening by
  length and modification time. If one differs, the repository is opened again under the same id with a new decision, so
  a program added to the config while the repository is open does not run either. A config that includes other files is
  read again instead, because which of them count can depend on the branch. A repository on a server is checked by every
  poll of its watcher, since a check per request would double its time: a program added there can run until the next poll.
- **Trust** is stored per absolute path in a JSON file (atomic replace), compared case-insensitively on Windows.
- **Prompt.** A restricted repository shows the trust prompt above its views, listing each setting with its value
  and origin file. "Keep restricted" collapses it into a banner for the rest of the window session ("Review…" opens
  it again); the repository is asked about again in the next session, because only trust is stored. Trusting
  refetches all data of the repository. Revoking trust belongs to the settings view (`DELETE /api/repos/{id}/trust`).
- **The security test** builds a repository whose config points `core.fsmonitor`, a clean filter, textconv, a diff
  command and `gpg.program` at a marker script; untrusted reads never run it, and a trusted control proves each of
  them would run. A second case puts a clean filter and `core.fsmonitor` into a submodule of a repository without
  commands; Burl's reads never run them, while plain `git status` does. Writes have the same pair of checks (refused and
  nothing run, then run once trusted) for a signing key command, a planted `exec` step and the hook of a local remote,
  and another test puts programs named `git` and `ssh` into the current directory.

## Benchmarks

- **`tests/Burl.Benchmarks` is one tool for the whole of 4.10.** `make-large-repo` streams the synthetic repository into
  `git fast-import` (deterministic seed, about a minute at full size; the extra branches track main), `targets` times
  open-to-status, switching to a changed file (both versions and hunks), file reads, the first and the following
  history pages with their graph, ahead/behind of the 200 branches, expanding tree directories and a long blame
  through the same services the API uses (quick-open, which runs in the browser, has its own script, see Files and
  blame), `micro` runs the parser and graph layout benchmarks with BenchmarkDotNet in process, and `compare` checks a run
  against the previous one.
- **Regression rule with a noise floor, on the same processor.** A measurement regresses when it is more than 20 %
  slower than in the latest successful run on the same processor model _and_ slower by more than an absolute floor
  (1 ms end-to-end, 0.05 ms for parsers). Shared CI runners vary by more than 20 % on sub-millisecond timings; the
  floor keeps those from failing the workflow. Hosted runners come with several processor models (unchanged parsers
  measured 1.4× slower on one than on another), so each run records its model (`processor.txt`) and is compared only
  with a run on the same one; the first run on a model is its baseline. The targets apply to every run.
- **No cache for the large repository.** Building it is faster than restoring 100k files from the Actions cache.

## Application shell

- **Native window frame.** The window keeps the operating system's title bar and buttons. The app's own title bar
  below it holds the repository tabs and the theme switch; a frameless window would need custom drag regions and
  resize handling on every platform.
- **Tabs are the server's open repositories.** `GET /api/repos` lists them in opening order, or in the one that the user
  gave them (`PUT /api/repos/order`), so a page reload and a command forwarded from a second launch show the same tabs.
  Repository ids are valid for one session.
- **Tabs are dragged with pointer events** (`useTabDrag`), not with the drag and drop of HTML: that shows a picture of the
  tab, differs between the web views, and cannot make room for it. `tabOrder.ts` has the rules without the page. A tab takes
  the place whose middle its left edge has passed. Behind the last tab of an expanded group there are two places that look
  the same, in the group and out of it, so it counts how far the tab is from there and where it came from; the line below
  the tab shows the group while it is dragged. The same places in the same order are the steps of `Ctrl+Shift+PageUp` and
  `Ctrl+Shift+PageDown`. The page shows the new order at once and goes back to that of the server when it refuses.
- **Routing.** React Router (`react-router`, data router) maps every view to a URL (`/repo/:id/changes?change=…`),
  so forwarding a command line is a navigation. Selection changes use `flushSync`, so a key pressed right after a
  click acts on the new selection.
- **Settings** live in `settings.json` next to the trust store (`%APPDATA%\Burl`, `$XDG_CONFIG_HOME/burl`):
  UI preferences and the ten most recently opened repositories, written atomically.
- **Damaged files.** A settings, trust or app state file that is not JSON, or names a value twice, does not stop
  Burl: it is moved to `<name>.damaged`, the defaults apply (so no repository is trusted), and a notice names the file
  until it is dismissed (`/api/app/damaged-files`). A single value that does not fit, for example one of a newer version after
  going back to an older one, or a number out of its range, is left out instead: its default applies, the other values
  stay, the original is copied to `<name>.damaged` and the notice names what was left out.
- **Settings that cannot be saved** (a read-only or full disk) refuse the change that needed them, not the work: a
  repository opens although the recent list is not saved. On Windows a rename that another program refuses for a
  moment is tried again.
- **Settings page.** Every preference is on `/settings` (`Ctrl+,`) and applies at once: theme, code font and size,
  the diff viewer's defaults (the toolbar changes the same preferences), the change list layout, annotate columns,
  update checks; then the external editor, the recent repositories and the keyboard shortcuts. Window size and
  position are restored without a setting (except on Wayland, see below); favourite branches are marked in the
  branch tree.
- **One search for all settings.** The field above the settings has the focus when the page opens and with every `Ctrl+,`. A
  setting is found when all words are in its section, label, hint, choices or in the other words that are kept for it
  (`settingItems.tsx`), a shortcut also by its combination. A section that is hidden keeps what is not saved in it.
  Settings of git are found by their texts, not by their values: the page names them and takes the search along to `/git-settings`,
  which has the same search (`ui/searcher.ts`), so that the settings page starts no git.
- **Code font.** `CodeFont` is a CSS font family put before the built-in monospace fonts (empty: only those),
  `CodeFontSize` 8–32 px. Every code editor follows them at once; the line height is 1.52 × the size, and code that
  lines up with editor lines (the annotate gutter) reads it from the editor.
- **Editor test.** `POST /api/editor/test` writes a sample file to the state directory and opens it at line 3 with
  the saved editor settings, so the test shows what opening a file from a diff will do.
- **App state** is not a setting: `app-state.json` in the state directory (`%LOCALAPPDATA%\Burl`,
  `$XDG_STATE_HOME/burl`) keeps what the next start restores, so deleting it loses no preference. The window's
  normal bounds and maximised state are saved when it closes; while it is maximised or minimised the last normal
  bounds are kept, moved to the monitor of the maximised window when the system took it to another one. At start the
  saved window must have its top edge (120 × 32 px) on a monitor's work area, else it opens in its size, centred on
  the primary monitor; a window larger than its monitor is shrunk into it. Wayland does not let applications read or
  set a window position, so there only the size (at most that of the largest monitor) and the maximised state come
  back, and the compositor chooses the monitor. The preference `RememberMonitor`, which Settings show only there,
  opens the window through X11 instead (`gdk_set_allowed_backends`, so a `GDK_BACKEND` of the user comes first). It
  is off by default, because the compositor scales X11 windows on a monitor with a fractional scale, which blurs
  text. The Wayland protocol for restoring windows (`xdg-session-management`) needs a newer toolkit than the GTK 3
  of the web view.
- **Tabs of the last session.** The UI saves the open tabs (order, each tab's view as its route below
  `/repo/{id}/` with the query, and the active tab) 300 ms after a change, by repository path. A start whose launch
  opened no repository (no path, and the current directory is not one) restores them; a start with a repository
  opens only that one, and the start page offers "Reopen N tabs" until the last session is restored or the app
  ends. The host keeps the last session in memory from its first read, so saving the new tabs does not lose it,
  restores it at most once, and decides about the automatic restore once per run (a reload of the page does not
  restore again). It has two steps, so that a server without a connection does not keep the other tabs back: first the
  tabs on this computer whose drive answers within a second, then the rest, each in its old place among the others.
  When the active tab is one of the rest, the start page stays until it is open, unless the user goes to another tab.
  Tabs whose folder is gone or that cannot be opened are listed in a notice. A tab on a server or a drive that was not
  reached is not lost: it stays among the previous tabs and is saved with the open ones, in its old place, so the
  notice's Retry, the start page and the next start try it again, until the user closes it; after one failure the
  other tabs of that server are not tried in the same run, and all drives are asked at once. Only Windows tells a
  drive that is not connected from a folder that is gone. Unsaved edits are not restored; closing still asks about
  them. Switching tabs returns to the tab's last view.
- **Every tab has its own state.** The components of a repository are mounted per repository id. What must survive
  leaving a view or a tab (a running write, its failure, the question it left, the undo of a discard, the commit
  draft) is in `RepositoryStates`, keyed by repository. A write holds the state object of the repository it started
  in, so its result reaches the right tab, or none when that tab was closed.
- **Tab groups** are UI state, not settings: a group has a name (may be empty, then its colour names it), one of
  the eight lane colours and a collapsed flag. A group's tabs stand together where its first tab is, so the strip
  never splits a group; a group left without tabs is dropped. Groups are saved with the tabs of the session and
  come back with them; the host keeps only groups that still have a tab and refuses an unknown colour. A page that is
  loaded again within a run gets the views and groups from what was saved in that run (`GET /api/app-state/tabs`).
- **Change list layout.** Flat (git's order, directory beside the name) or a directory tree (directories first,
  then files, by name; single-child directory chains joined as `src/app`). The layout is a saved preference;
  collapsed tree directories are per window session. Keyboard navigation and F7 follow the rows shown, so
  collapsed paths are skipped.
- **Compare a file with a revision.** The change list's context menu (right click, Shift+F10 or the menu key)
  opens a picker with branches, remote branches, tags and the file's last 50 commits; any other revision
  expression can be typed and is resolved by `/log?ref=…&take=1`. The choice becomes the Changes view's
  `?rev=&label=&path=` scope (the old path of a rename is added, so the rename is detected), the same URL
  `burl diff <rev> -- <path>` opens. Untracked files are in no revision, so the action is disabled for them.
- **Opening.** The window's native folder dialog (Photino), a typed path or the recent list. Neither web view gives the
  page the path of a dropped folder (WebView2 never did, WebKitGTK hides `file://` URIs), so a drop cannot open one.
  `app/dropGuard.ts` refuses dropped files and links, which the web view would otherwise open in place of Burl.
- **Launch requests.** `burl <path>`, `burl diff`, `burl log`, `burl show` and `burl blame` queue a request; the UI takes the queue once it has loaded
  (`POST /api/app/launch-requests/take`). A launch without a path queues the current directory as an implicit
  request, which the UI drops silently when it is not inside a repository (for example a start from the desktop
  menu). A request that fails does not stop the others; each failure is shown until it is dismissed.
- **Requests of the UI** (`api/queryClient.ts`). An answer of the host is final, also a failure: git would only say the
  same again. Only a request without any answer is sent again, twice. Requests go out while the computer is offline,
  because the host runs on it.
- **Lint.** `react-hooks/incompatible-library` is off: it reports components that React Compiler would skip
  (TanStack Virtual), and Burl does not use the compiler.

## Keyboard shortcuts

- **One registry, one listener.** `keyboard/commands.ts` lists every command with its id, title, category, default
  combinations and scope. `KeyboardProvider` holds the only `keydown` listener on the window; components register
  handlers with `useCommand` while they are mounted, and the latest registration wins. Presses a component already
  handled (`defaultPrevented`) and plain typing in text fields are left alone. File-list commands (`Ctrl+D`) are
  matched by the focused list through the same keymap. The Monaco editors handle only their own editing keys; the
  rest reaches the window, so `F7` works in an editor as everywhere else.
- **Dialogs are modal for the keyboard too.** Every dialog uses `ui/Modal.tsx`. While one is open, a combination of
  a global command does nothing, so the tab or the view cannot change under a question about it, and `Tab` stays in
  the dialog. When it closes, the focus returns to where it was before it (`useReturnFocus`), also past a dialog it
  replaced, unless the code that closed it moved the focus itself.
- **A view shortcut moves the focus into the view.** The main list of the view (`data-view-list`) gets it; until the
  list is loaded the focus waits on `<main>`. The shortcut of the view that is already open only moves the focus, so
  its filters and selection stay. A click on the navigation rail does not move the focus.
- **A view comes back as it was left.** The rail and the view shortcuts open a view with the query it was left with
  (filters, selected commit or file), and folded groups and open directories stay (`useKeySet`). Both belong to the
  repository tab and end with it. The icon of the view that is already open clears its filters and selection; links
  inside the views, such as "All commits", open them without any.
- **A new address is rendered at once.** React Router renders it as a transition by default, which later input may
  overtake: `Ctrl+W` right after a click on a tab closed the tab shown before. `useTransitions={false}` renders it
  before the next key or click; switching views and tabs became faster too, because the first frame already shows them.
- **An action that ends late does not take the user away.** A repository that opens slowly after the user went to
  another page is only added as a tab (`useShownPath`), closing a tab changes the page only when that tab is still
  shown, and a dialog that was closed gives up what it asked for.
- **A held key moves only the selection.** The details of a list and the address follow a single move at once, but
  not the moves of a held key: the last one is shown when they pause for 120 ms (`useSelectionAhead`). Each row passed
  would cost up to four git processes, and WebKit throws once the address has changed 100 times in 10 seconds, which
  stopped the selection in the window on Linux. For the same reason held keys repeat a command every 120 ms at most.
  A change of the address that waits, such as this one or the text filter of History, is dropped when the address has
  changed meanwhile: the page follows a new address only with its next rendering, and would replace it with its own.
- **Combinations as text.** `Ctrl+Shift+Tab`: modifiers in the order Ctrl, Alt, Shift, Meta, then the key. Letters
  follow the keyboard layout; digits, punctuation and the other keys are named by their position
  (`KeyboardEvent.code`), so `Ctrl+1` also works on layouts whose number row types other characters. AltGr is never
  part of a shortcut.
- **Only changes are stored.** `settings.json` keeps `KeyboardShortcuts.Overrides`: command id → combinations, an
  empty list for a command without a shortcut. `PUT /api/settings/keyboard-shortcuts` checks only the shape (the id
  and combination grammar, at most 4 combinations per command and 500 commands); ids the UI does not know are kept,
  so an older version does not drop what a newer one stored. A combination another command has moves only after
  confirmation.
- **Open and reopen go through the start page.** "Open a repository" (`Ctrl+O`) shows the start page and its folder
  dialog, or focuses the path field where there is no dialog. "Reopen closed tab" (the last 20 of the window) asks
  the start page to open the repository in the view it showed and replaces that history entry, so its errors appear
  where opening errors always do. The tab session names what to open, not the navigation, of which a quick second one
  can drop the first; a tab that is still closing is waited for. The dialogs to clone and to create a repository are
  part of the start page as well; the navigation state says which one is shown, so their commands work from every view.
- **Command palette.** `Ctrl+K` lists every global command that has a handler where it is pressed, with its
  current combinations, and runs the chosen one through the same handler as its shortcut (`KeyboardContext.run`).
  Commands of focused lists are not listed: they act on the focused list. The search is the quick-open matcher over
  "category: title". "Go to a branch, tag or commit" picks a revision with the revision picker and shows the History
  view from it with that commit selected, as `burl show` does; it has no default combination.
- **The editor keeps its own chords.** A focused Monaco editor handles `Ctrl+K` (the first key of its chords) and
  `Ctrl+G` (go to line) itself, so the palette also has `Ctrl+Shift+P`, which works in the editor.
- **Browser mode.** A browser keeps some combinations (`Ctrl+Tab`, `Ctrl+W`, `Ctrl+Shift+T`) before the page sees
  them; the window mode receives them all.

## Single instance

- **One running instance per user and state directory.** At start Burl opens `instance/instance.lock` in the
  state directory exclusively (`FileShare.None`, an `flock` on Unix). The operating system releases the lock when
  the process ends, also after a crash, so no stale lock is left. The smoke test does not take part.
- **No server for a launch that is forwarded.** `LaunchServices` reads the configuration, asks for the lock and, for a
  command that names revisions or files, git; only a process that becomes the running instance builds the server. So
  `burl .` returns after 0.1 s instead of 0.2 s, and `burl.exe` starts `burlw.exe` that much sooner.
- **Forwarding.** A later launch that cannot take the lock connects to the running instance, sends its launch
  request and exits with 0. On Windows the transport is a named pipe whose name is derived from the instance
  directory (pipe names are global), opened with `PipeOptions.CurrentUserOnly`; the first pipe instance is created
  with `FirstPipeInstance`, so no other process can hold the name first. On Linux it is the Unix domain socket
  `instance/instance.sock`, or `$XDG_RUNTIME_DIR/burl-<hash>.sock` when that path is longer than the 107 bytes a
  socket address holds. The running instance queues the request, publishes `launch-requested` on
  `GET /api/app/events` and the UI opens the repository in a tab. An instance that is starting does not listen yet, and
  one that ends lets go of the lock, so the launch tries both again until it is taken or becomes the running instance
  itself. When the instance does not answer within 10 s, the launch exits with 1 and a message on stderr.
- **Protocol.** One JSON line each way: `{version, launch}` and `{accepted, error}`, at most 16 MiB (a shell expands
  `burl log -- *.md` to any number of paths), 5 s per
  client. A launch is sent with the oldest protocol version that carries it: 1 for a repository or `burl diff`,
  2 for the history target of `burl log` and `burl show`, 3 for the Files target of `burl blame` and `burl log -L`,
  4 for the Compare target of `burl diff a..b` and `a...b`.
  Enums travel as their names. A running instance of an earlier release keeps taking the
  launches it understands and refuses the others with a message, instead of showing the wrong view. The running
  instance refuses versions outside the range it speaks and a path that is neither absolute nor on a server.
- **Access.** The instance directory is created with mode 0700 on Unix, so only the user can reach the socket; a
  socket file left by a crashed instance is replaced by the next lock holder. On Windows the lock lies in the
  user's local application data and the pipe accepts only the current user. A process without access to the lock
  starts on its own, and later launches are not forwarded to it.
- **Reveal.** The window is restored when it is minimised. Bringing it to the front is up to the window manager
  (Wayland compositors do not let an application take the focus), and in browser mode the tab stays where it is.

## Diff viewer

- **Own view on two Monaco editors**, not Monaco's diff editor: the hunks come from git (`GET …/hunks`, the same
  diff algorithm and whitespace options as the command line), and Monaco only shows text. Untracked files and files
  of a repository without commits get one synthesised "added" hunk instead of a git call. The diff does not wait for
  `git config --get diff.algorithm`: both start together, the diff with the algorithm that applied when the repository
  was opened, and it runs again only when the answer is another one.
- **Files that git stores in another form.** git compares what it stores: the pointers of Git LFS files, and what a
  clean filter makes of a working-tree file. The page shows the objects and the files on disk, so their lines are
  compared instead (`ShownDiffService`, the same `git diff --no-index` as for texts being edited): always for a
  pointer, and for another filter only when it changes the hunks. Such a diff is marked `isConverted`: its lines are
  not git's, so the file is staged whole. No `git lfs` command runs. An object that is not in the local store, or is
  no text, has no lines to compare. The store is the one `lfs.storage` names; when the repository's own config sets it, only
  after the repository is trusted, because the path can lead to another computer. The added and deleted counts of the lists
  stay git's own.
- **Images** are files with the name of an image and its first bytes (`ImageSignature`), so a symbolic link or a
  pointer named `logo.png` is shown as the text that it is. SVG files are text. The browser decodes the picture; the
  page says when it cannot.
- **Submodules** are shown as the commit they stand at, on every side, because git keeps nothing else of them. What a
  path is comes from `ls-tree` and `ls-files --stage` (`RecordedEntry`): `cat-file` reports a submodule like a missing
  path before git 2.51. The checked out commit is the one that `git diff` names, so no git runs inside the submodule for
  it. A submodule has no lines to stage or annotate, but it has a history.
- **Monaco import set.** `monaco-editor/editor`, the basic language tokenizers and only the editor features a
  viewer needs (find, folding, clipboard, selection, word and line operations, bracket matching). No language
  services, suggestions, hovers or code actions, so only the plain editor worker is bundled.
- **Loading.** The editors are loaded lazily (`app/preloadable.tsx`), so the start page and the change list do not wait
  for Monaco. A view whose chunk is loaded renders at once; with `React.lazy` alone it shows its placeholder first,
  which React then keeps for 300 ms. Monaco is its own chunk (`monaco-*.js`, about 3.2 MB minified, read from the local disk); the build's
  chunk-size limit is set just above it, so a regression in any other chunk is still reported. Once the window has
  reported ready, the editor chunks are loaded when the browser is idle (at the latest after 2 s), so the first diff
  does not wait for Monaco to be read and parsed.
- **Security override.** monaco-editor 0.58.0 pins a vulnerable `dompurify` 3.4.17; `pnpm-workspace.yaml` overrides
  it to the patched 3.5 line (same major). The override is removed when Monaco ships a fixed version.
- **Collapsed unchanged lines** are folding ranges from a provider registered for the viewer's own model scheme,
  folded with `editor.fold`. An "N unchanged lines" view zone under each fold expands the region in both editors.
  Monaco's text layer covers view zones, so the bar reacts to the editor's mouse events, not DOM listeners.
  Regions are collapsed and expanded through the folding contribution's model (`editor.contrib.folding`,
  `getFoldingModel`), not the fold commands: the commands reveal the cursor when they complete, which moved a side
  the user had scrolled in the meantime back to its cursor. Monaco offers no public API for this, so
  `diff/folding.ts` checks the contribution at run time and fails with a clear error after a Monaco upgrade that
  changes it; the E2E tests of collapsing and synchronised scrolling cover it.
- **Lines are the editor's, not git's.** git ends a line only at LF, Monaco also at a CR alone (progress output kept in a
  file, old Mac files). Hunks, blame and line ranges are converted where they enter or leave the page (`gitLines.ts`);
  a line of git that takes several lines of the editor is highlighted, staged and annotated whole.
- **Synchronised scrolling** maps a line on one side to the other with a piecewise-linear function over the hunk
  ranges (binary search, O(log n) per scroll event). Ribbons between the editors are SVG paths drawn for the visible
  range only.
- **Intra-line highlighting** (words, characters, whole lines or none) is computed in the browser with `diff`
  (jsdiff) for changed line pairs, but only for the visible lines and 50 lines around them, so it does not matter how
  much changed in the file. A pair with more than 200 edits is highlighted whole. While the user types, the decorations
  move with the text and are made again when git's hunks of that text arrive.
- **Files with very many changes.** git's `histogram` looks through the rest of the file again after every change, so
  20,000 changes in 140,000 lines take it 8 s. When it takes longer than 250 ms, git also compares with `patience`, from
  which histogram is derived; if the changes times the lines are more than 150 million, that result is used
  (`HistogramLimit`). The size decides, so staging lines usually finds the same changes as the diff shows; when it does not, it
  refuses with 409 `diff-changed` and writes nothing.
- **Navigation.** F7 / Shift+F7 move between changes; at the last change the first press shows a hint and the second
  press opens the next file, as in the change list order.
- **Preferences** (layout, highlighting, whitespace mode, collapsing and context lines, synchronised scrolling,
  wrapping, syntax highlighting) are saved in `settings.json`. Missing values in an older file fall back to the
  defaults; the API validates them (`AddValidation`, data annotations).
- **Encodings.** The toolbar shows the encoding each file was decoded with and how it was chosen (byte order mark,
  `working-tree-encoding`, valid UTF-8, fallback). A picked encoding applies to both sides of the current file for
  the session only and goes back to detection when another file is selected; it is not saved. `GET /api/encodings`
  lists the offered encodings (Unicode, the Windows and ISO-8859 code pages, common Cyrillic and East Asian ones,
  plus the configured fallback) under the web names that `/file` accepts and reports. Hunks still come from git,
  which compares bytes, so a different encoding changes the text shown, not the lines that changed.
- **Changes the lines do not show.** git's header tells a changed file mode, and its `-U0` lines the line endings of
  changed lines after `autocrlf` and the attributes. `FileHunks` carries both and the toolbar names them ("now
  executable", "only line endings: LF → CRLF"). `burl difftool` compares text without its line endings, so it takes
  them from both files.

## Editing in the diff viewer

- **Saving** (`PUT …/file?path=`) is the only write Burl makes without git. The request carries the text, the encoding (web
  name), whether to write a byte order mark, and the SHA-256 of the bytes the edit started from (`contentHash` of
  the working-tree read). A different hash on disk, or a deleted file, answers 409 `file-changed-on-disk` with the
  current hash; nothing is written.
- **Bytes.** Line breaks of the text are rewritten to the file's style on disk (LF for files without line breaks;
  NEL, LS, PS and form feeds are content). In a file that mixes them git compares the two texts, so that a line the
  user did not touch keeps its line break: a changed line takes that of the line it replaces, and an added one the
  dominant style (LF on ties). Characters the encoding cannot hold answer 422
  `unrepresentable-characters` with the list, instead of a replacement character.
- **Untouched bytes stay.** A file whose bytes do not come back when its text is encoded again (invalid sequences, two
  sequences for one character) is read-only in that encoding (`isLossy` of the read): a save would replace bytes the
  user did not touch. A notice asks for another encoding, and a save checks the file again (422 `lossy-encoding`).
- **Atomic replace.** A temporary file next to the target, readable only by the user and flushed to disk, is renamed over
  the target, so at any moment, also after a power cut, the name leads to the old or the new file. On Unix the
  permission bits are copied first, so an executable script stays executable. Hard links to the file are not kept, as
  with any editor that saves atomically. Read-only files, and on Windows files that the user has no right to write or
  delete, answer 422 `file-read-only`.
- **Atomic replace on Windows.** `ReplaceFile` moves the target away first: a program that opened the file at that moment
  found none. So Burl gives the temporary file what Windows stores beside the content (`WindowsFile`): the access
  rights, further data streams, the hidden, system and "not indexed" marks, the creation time, and the users who can
  decrypt an encrypted file. A single file loses its compression, 8.3 name, object id and extended attributes, as with
  `ReplaceFile`; WSL keeps Linux permissions in the last ones on a drive mounted with `metadata`. The file stays closed
  to others until it is written, so no virus scanner gets in between. Windows refuses the rename while the target is open
  anywhere, so it is tried again for half a second (`FileReplacement`, also for Burl's own files). For a program that
  keeps the file open but shares its deletion, the last attempts rename with POSIX semantics. That works there, but
  measured on NTFS, a program that opens the file during such a rename can find none, so it is not the first choice.
- **A swap that fails halfway.** A file system that deletes the target before it renames can fail in between. Then the
  temporary file is the only copy: it takes the free place, and when that fails, it stays and the error names it. This
  counts only right after a failed swap, so a file that another program deletes between two attempts stays deleted.
- **A save takes turns with git.** git looks for local changes only before it starts to write, so a file saved during a
  switch, a pull or a hook that puts changes aside would be overwritten without a word, or would bring the old
  version onto the new branch. So a save waits for Burl's writes in the same working tree
  (`RepositoryWriter.RunOnFilesAsync`); a fetch and a push change no files and hold up no save, a pull does from the
  end of its fetch. For another git process it waits while `index.lock` exists, at most `IndexLockWait`, and is then
  refused (409 `repository-locked`); the edit stays in the buffer. Right before the swap the file is read again, as
  other programs know no turns.
- **Allowed targets.** A path inside the working tree (the same validation as reads: no `.git`, no directory link
  leading outside or into `.git`, also not through another link) that is a regular file. Symbolic links, directories,
  FIFOs, sockets and devices are refused. .NET reports FIFOs and devices as normal files on Linux, so the type comes
  from `statx(2)`, whose structure layout is the same on every Linux architecture; reads refuse such files too,
  because opening a FIFO blocks.
- **Hunks while typing** (`POST …/diff/hunks-for-buffer`): the old side (as shown, with the chosen encoding) and the
  buffer are written as UTF-8 with LF line breaks to a scratch directory and compared with
  `git diff --no-index -U0` with the user's diff algorithm and whitespace mode. The texts are compared, not the
  bytes, because the buffer's line breaks are rewritten on save; a line-ending-only difference between the old side
  and the file on disk shows again once the file is saved.
- **Scratch files** live in a per-process directory under the system temp directory (mode 0700 on Unix), deleted
  after each comparison and, with the directory, when Burl exits. A crash leaves the directory to the system's temp
  cleanup; Burl does not delete directories of other running instances.
- **Edit buffers** live in one store in the web app, per repository and path, and outlast switching files,
  views and repository tabs, so switching asks nothing. Closing a repository tab with unsaved files asks to save
  all, discard or cancel. A clean buffer follows the file on disk; an edited one keeps the user's text and shows a
  banner when the file changes (reload from disk) or disappears (discard). The hash the edit started from goes with
  the save, so a change on disk between the banner and the save is still refused. A buffer that differs from its
  file only in line breaks is clean: the editor joins mixed line breaks into one kind as it loads a file, so a
  typed and deleted character would otherwise hold the old text against later changes on disk.
- **While a save runs** typing goes on, and `Ctrl+S` saves again after it; saves of one file never overlap. The git
  writes of the repository wait for the saves that are running, so staging right after `Ctrl+S` takes the new text. The
  questions about unsaved edits wait too, for a second at most (`EditBuffers.afterSaves`). A read of the file that was
  asked for before the save ended holds the text it replaced and is ignored, also when the file is opened again before
  it was read once more.
- **Quitting with unsaved edits.** The UI reports to the host whether it holds unsaved edits
  (`PUT /api/app/unsaved-changes`). While it does, closing the window sends `close-requested` on the app event
  stream instead; the UI asks to save all, discard or cancel (listing the files of every repository) and closes the
  window through `POST /api/app/close`. When no UI is connected to answer, the window closes. Stopping the
  application (Ctrl+C, smoke test) closes it without asking. In the browser mode the browser's own leave-page prompt
  asks (`beforeunload`).
- **Where editing applies**: the working-tree side of a text file (unstaged and untracked changes, comparisons
  with a revision), side by side. The unified
  layout shows the edited text read-only. The colours and ribbons follow the buffer. The collapsed regions do not:
  they come from the hunks of the file on disk and move with the text (model decorations), so typing does not fold or
  unfold the text around the cursor. When the old side or a view setting changes under an edit, they are taken once
  from the buffer's hunks. A region with the cursor in it is not collapsed.
- **Cursor and scroll position** belong to the user. A jump to a change happens once, not again with every new set of
  hunks; the two sides have separate models, so a new old side leaves the edit and its undo history alone; a model
  replaced by a newer version of the same file gets the view of the old one.
- **Merging with a newer file on disk.** The banner for a file that changed on disk offers **Merge…** next to
  **Reload from disk**. The merge view shows the file on disk, the result and the edit as it was when the merge
  started; the result starts as the edit but is apart from it until it is saved, so Cancel leaves the edit as it was. An
  unfinished merge stays with its file when another one is shown.
  Arrows copy a change from either side into the result (one undoable edit each); the result can also be edited.
  Both gutters get their hunks from git (`POST …/diff/hunks-for-texts`, the same scratch-directory comparison as
  the buffer hunks). Saving writes the result with the hash of the version on disk shown on the left, and then
  makes it the buffer's text, so a further change on disk is refused again instead of being overwritten. The merge view shows
  whole files (no collapsed regions) and follows the result's scroll position on both sides.
- **Revert arrows** appear on the ribbons only while the hunks describe the current text (not while a newer edit
  waits for its hunks), so an arrow never replaces lines that have moved. Reverting replaces whole lines, line
  breaks included as git counts them, and is one editor edit that `Ctrl+Z` undoes. A diff that ignores whitespace hides
  a missing final line break, so lines put back after such a line get one before them.

## History

- **Pages from `git log` with read-ahead.** `/log` pages with `--skip`/`--max-count` in `--topo-order`. Revisions,
  `^rev` exclusions and `a..b` / `a...b` ranges are resolved to commit ids with `rev-parse` first, so nothing from a
  request reaches git as an option. "All refs" means `--branches --remotes --tags` and HEAD (not `--all`, which also
  walks the stash and notes). The cost of a `git log` is mostly fixed: before its first commit, `--topo-order` walks
  down to the oldest start point, which for hundreds of branches far behind takes about 130 ms on the synthetic large
  repository whether it returns 100 commits or 1000. One `git log` therefore reads five pages; the commits after a
  page are cached (`HistoryCache`) under the same key as the graph state below plus the filters, and the next page
  at that position comes from them. Every fifth page reads again.
- **People are who `.mailmap` says**, as in `git log` and `git blame`: the lists, the details of a commit, the list of
  authors and the author filter (`--use-mailmap`, so `log.mailmap` does not make the filter differ from the list).
- **Filters stay in git where git has them.** Authors are e-mails (or `name <>`, for commits converted
  from a system without e-mails), matched literally (`--author=<escaped>`,
  `--basic-regexp --regexp-ignore-case`, so the repository's `grep.patternType` does not change them); dates are
  `--max-age`/`--min-age` (the committer date, as `--since`/`--until`); paths are pathspecs. `--parents` turns on
  parent rewriting, so a path-limited history keeps its merges and forks and can be drawn as a graph. Author, date
  and text filters leave gaps in the parent chain (git rewrites parents only for paths), so such a list is not
  drawn as a graph.
- **Text search runs in Burl.** It covers the message, the commit id and the author's name and e-mail, which no
  single git option does. `git log` with the other filters streams `%B` and Burl keeps the matches of the page,
  stopping git once the page is full; regular expressions are .NET ones with a match timeout. A later page scans
  from the start again.
- **The graph is laid out in Burl, page by page.** Every row of an unfiltered (or only path-limited) page carries
  the commit's lane and the line segments to the next row: lines that pass by, lines into the commit and lines from
  it to its parents. A lane is held by the commit id it waits for; the first parent stays in the commit's lane, a
  freed lane is reused, and a line already waiting for that parent further right moves left into it, so lines never
  shift sideways otherwise. The lanes at the end of a page are cached (`HistoryCache`, LRU of 256) under the git
  directory, the resolved revisions, the paths, the page boundary and, for all refs, a hash of the ref targets; a
  cache miss replays the skipped commits with one `git log --format=%H%x00%P`. A moved ref therefore starts a new
  layout instead of continuing a stale one.
- **Commit detail** is one `git show`: the header with `%G?`/`%GS` (git verifies the signature with the configured
  program; in an untrusted repository its own `gpg.*.program` is neutralised), then `--raw --numstat` against the first
  parent (`-m --first-parent`; a root commit against the empty tree), which lists the files with their status and again
  with their line counts. `--name-status` cannot be combined with `--numstat`.
- **Few git processes.** A process takes a few milliseconds on Linux but tens of them on Windows, more than most reads
  themselves. HEAD, full ref names and full ids are resolved by the running `git cat-file --batch-check`; other
  revisions need `rev-parse`, because `cat-file` reads the config, which `@{u}` depends on, only once.
- **Upstream state only for the branches shown.** `/refs` names each branch's upstream (`%(upstream:short)`) but
  counts nothing: `%(upstream:track)` walks the history of every branch (1.5 s for 200 branches far behind their
  upstream). `/refs/tracking` counts the branches the UI shows. Branches that share an upstream are counted in one
  `for-each-ref %(ahead-behind:<upstream id>)` call (git 2.41), which walks the history once for all of them; one call
  with many different bases is slower than separate calls, so each upstream gets its own call, four at a time. Older git counts each
  branch with `rev-list --left-right --count`. A branch at the commit of its upstream is not counted at all. An upstream that no
  longer exists is reported as gone.
- **One damaged ref does not take the others away.** A ref file left empty by a power failure, a copy made by a sync program
  (`main (conflicted copy)`) or a ref to a missing commit makes `git log --branches` fail for all of them, and a missing
  object makes `for-each-ref` list nothing. When such a command fails, Burl looks for the refs that lead to no object (the
  warnings of `for-each-ref` and `cat-file --batch-check`) and runs it once more without them: `--exclude` for a walk, the
  names of the readable refs for a list. The check costs nothing while all refs are fine. `/refs` names the refs left out, and
  the Branches view shows them with the reason.
- **A last commit that git cannot read.** With an empty file of the current branch, or with none at all, git takes the
  branch for one without commits: all files are new, unstaging removes them from the index, and with the file gone a commit
  starts a new history. The reflog of the branch tells: git deletes it with the branch, so one that is left belongs to a
  branch that was lost. When the commit or one of its directories is damaged, git only fails. The status then says which
  branch it is (409 `head-unreadable`, `UnreadableHead`), and no write starts from it. The way out is a branch at an earlier
  commit. git refuses to switch to it, because it cannot tell which files have changes, so Burl creates the branch with
  `update-ref` and points HEAD to it with `symbolic-ref`: no file and nothing staged changes, and the work of the lost commit
  shows up as changes.
- **History view state is in the URL.** The filters (`ref`, `path`, `author`, `since`, `until`, `text` with `regex`
  and `case`), the selected commit and the file of it whose diff is shown (`file`) are query parameters of
  `/repo/{id}/history`, so `burl log` and a restored tab open the same list. Without a `ref` the view lists all
  refs. Dates are whole local days. Opening a file's diff is a new history entry, so Back returns to the list; the
  diff takes the place of the list and follows the file selected in the detail. Pages load as the list scrolls (`useInfiniteQuery`, `skip` = commits loaded so far) and the graph column is as wide as the widest lane of
  the loaded rows, up to 24 lanes. Children of a commit are the loaded commits that name it as a parent.
- **Branch tree and filter bar write the URL.** A click in the tree, a checkbox or a removed chip replaces the
  filters in the query string in one navigation; the text search does so after a 300 ms pause in typing. A click
  limits the history to one ref, `Ctrl+click` adds or removes one. Favourites are saved in `settings.json` under the
  repository's common git directory, so the worktrees of one repository share them. Ahead/behind is asked for the
  local branches with an upstream among the rendered rows, 150 ms after scrolling stops, and the previous counts stay
  on screen meanwhile. Paths are typed relative to the repository root. The authors load when the user filter opens or
  is set, because git reads every commit of the repository for them (1 s for 60,000 commits).
- **Commit-graph hint.** When the first page takes longer than `Burl:History:SlowFirstPage` (1 s) and the
  repository has no `objects/info/commit-graph(s)`, the page says so and the UI shows the command that writes one;
  Burl never writes it.

## Branches, stashes, worktrees, submodules and compare

- **Refs** carry the subject, author and committer date of their commit (peeled for annotated tags) from the same
  `for-each-ref`; reading the commit headers adds a few milliseconds for thousands of refs.
- **Stashes** come from `stash list -z` with the log format plus `%gd` and `%gs`. A stash is a commit with the base
  commit and the index as parents and, with `--include-untracked`, a root commit of the untracked files as a third
  parent; its changes and its untracked part are shown with `/commit/{revision}`, so there is no stash-specific diff.
- **Worktrees** come from `worktree list --porcelain`, with `-z` from git 2.36 (older git cannot represent a path with a
  newline). The current worktree is the one whose path equals the opened repository's top level.
- **Submodules** come from `submodule status`, which only reads the index, HEAD and `.git/modules`; none for a bare
  repository. `git submodule` is a shell script and slow, so without a `.gitmodules` the index is searched for submodules
  instead; one added without that file is asked for on its own.
- **Compare** resolves both revisions, takes their best common ancestor from `merge-base` and lists the files of
  one `diff --raw --numstat` from `a` (two-dot) or the merge base (three-dot) to `b`. Three-dot without a
  merge base is a 400. The commits of the range come from `/log?ref=a..b` or `a...b`.
- **Views.** Branches (`Ctrl+4`), Stashes (`Ctrl+5`) and Compare (`Ctrl+6`) follow the rail after Files. Choosing a
  ref in Branches shows its history; a worktree or an initialised submodule opens as a repository in a new tab, under
  its own trust decision.
- **Stashes** reuse the commit views: the stash commit against the commit it was made on gives the stashed changes,
  the untracked commit (a root commit) gives the untracked files, and a file's diff takes the place of the list as in
  History. The URL names a stash by its commit id (`?stash=`), which does not shift when stashes are added.
- **Compare URL** is `compare?a=&b=&mode=two-dot|three-dot`; the revisions are kept as chosen (ref name, commit id or
  expression), so a comparison follows its branches. The commits listed are those whose changes make up the files:
  `a..b` for three-dot, `a...b` (both sides of the fork) for two-dot.

- **Lost commits come from the reflogs.** `git log --reflog --not --glob=refs/*` lists what only reflogs still name. Stashes
  below the newest one and the HEADs of all worktrees are excluded as well (`--stdin`), because no ref reaches them. It is not
  `--all`, which fails when HEAD's own commit is missing, just when the list is needed.
  Each line of commits is shown once, by its newest commit, since a branch there brings all of them back. The reflog of
  HEAD says when and by what the commit was left. A dropped stash is not found: its reflog entry goes with it, and only
  a scan of all objects (`git fsck`) would show it. The list only reads; a commit is brought back by creating a branch.
  With `core.logAllRefUpdates=false`, and by default in a bare repository, git keeps no reflog. Nothing finds the commits
  then, so a reset, a history edit and the list itself say that instead of promising to find them (`keepsReflog`).

## Files and blame

- **Tree one directory at a time.** `GET /tree?rev=&path=` runs `git ls-tree -z -l <commit> -- <dir>/` for one
  directory, so a tree of 100k files loads as it is expanded. Entries come sorted for display: directories first,
  then by name ignoring case. Without `rev` the tree is HEAD's; an unborn HEAD gives an empty tree. A directory that
  does not exist at the commit is `404 path-not-found`.
- **Blame is streamed.** `GET /blame?rev=&path=` checks the revision and that the path is a file there (errors are
  problem details before anything streams), then runs `git blame --incremental` and sends each group as soon as git
  finds it, as a JSON array written while git runs. Chunks arrive in git's order, not by line number; the first
  chunk of a commit carries its details (author, committer, summary, boundary, `previous` commit and path), later
  ones only its id. All files use `--incremental`, small or large, so there is one code path; the line text comes
  from `GET /file` like any other file version. Paths that git quotes (a double quote, a backslash or a control
  character; `core.quotePath=false` keeps other characters as they are) are unquoted.
- **File history is `git log --follow`.** `GET /file-history?rev=&path=` lists the commits that changed a file
  (`--name-status --follow -M`), each with the file's path in that commit and the old path of a rename, so the UI
  can show the right version of every revision. Like `git log --follow`, it does not list merge commits: listing
  them needs `--diff-merges=first-parent` (git 2.31), and Burl supports git 2.30. With `--follow`, `--skip` also counts
  the commits of other files, so a page is read from the first commit and Burl leaves out the pages before it. git
  walks the whole history to find the last commits of a file (10 s for a file with 4 commits among 87 000), so the
  commits are streamed like blame: the newest ones show at once. Fewer commits than asked for mean the end.
- **Line history is `git log -L`.** `GET /line-history?rev=&path=&start=&end=` runs `git log -s -L<start>,<end>:<path>`,
  which tracks the range back through edits, moves and renames. git 2.30 refuses `-L` together with `--name-status`,
  so the result is commits only. The line count of the file is read first (`cat-file blob`), so a start past the
  last line is `400` before git runs; the end is clamped to the last line, as git does. A Git LFS pointer is refused
  there too, and Annotate shows no authors for it: git knows who changed the pointer, not the lines on the page.
- **Files view state is in the URL.** `/files?rev=&path=&tab=&line=&commit=`: the tree's revision (HEAD when
  absent; a picked branch name follows the branch), the open file, the tab (Preview, Annotate, History), the line kept
  in view and the commit selected in the file's history. Expanded directories are state of the tab, not URL state.
- **Annotate reads the blame stream as it arrives.** The client parses the JSON array incrementally
  (`JsonArrayReader`) and fills the gutter batch by batch; the text comes from `GET /file`. The gutter is a React
  column beside a read-only Monaco editor, positioned from the editor's line tops, so it can show several columns,
  age colours (by rank of author date, newest strongest), group borders, tooltips and a context menu. The same
  actions are in the editor's own context menu, for the keyboard.
- **Annotate steps are a trail, not browser history.** "Annotate previous revision" moves the whole view (tree
  revision, file, line) to the parent and path that `previous` names and keeps the line number of the commit's
  version. Back and Forward (`Alt+Left` / `Alt+Right` while there are steps) walk the trail; without steps the keys
  go back and forward in the app as everywhere else. Picking another file clears the trail.
- **History for selection shows the range's own diff.** `GET /line-history/diff?…&commit=` runs
  `git log -L<range>:<path> -p --format=commit %H` from the same revision and keeps the hunks of the one commit,
  stopping git once its patch ends: `-L` tracks the range through every newer commit, so the range at an older commit
  is only known by walking there. Patch content lines start with a space, `+`, `-` or `\`, so a line
  `commit <id>` always starts a commit. The selection is the editor's lines (an empty selection is the cursor's
  line); `Alt+H` works in the preview and in annotate.
- **Quick-open searches the index in a worker.** `Ctrl+P` lists the tracked paths once per repository tab
  (`GET /files`, `git ls-files -z` streamed while git runs) and keeps them until the next status change. The paths go
  to a Web Worker once per list, and every keystroke is a search there, so typing never waits for the matching. A
  path matches when it contains the query's characters in order, ignoring case. Matches in the file name, at word
  starts (after `/`, `_`, `-`, `.` or a camel-case hump) and in runs rank higher, then the shorter path. A query
  without `/` is matched in the file name first; a query that continues the previous one searches only its matches.
  The chosen file opens in the Files view, at the Files view's revision when it is open there and at HEAD otherwise.
  A bare repository has no index, so quick-open is off there.
- **Pickers** (go to file, branches, revisions, commands) share `usePickerSelection`: the option the user moved to
  stays chosen when the list changes under it, for example after a fetch in the background. Enter pressed before the
  search of files has caught up with the text waits for it, instead of opening a match of an earlier text.
- **Quick-open is measured in Node.** `src/Burl.Web/scripts/bench-quick-open.ts` runs the worker's matcher over
  200k paths (the large repository's paths, repeated under numbered top-level directories), types several queries one
  character at a time and reports the slowest keystroke (< 50 ms) in the result format that `compare` reads.
- **Measured.** The `tree-expand` target lists ten directories and one subdirectory of each on the synthetic large
  repository (< 100 ms). `blame-5000-lines` builds a separate repository with one 5,000-line file changed by 2,000
  commits and blames it to the last chunk (< 2 s).

## Live updates

- **One watcher per repository with subscribers.** `RepositoryWatchers` starts a `RepositoryWatcher` with the first
  `GET /api/repos/{id}/events` stream and stops it with the last one or when the repository is closed. The watcher
  uses `FileSystemWatcher` on the working tree and on the git and common directories that lie outside it.
- **Classification.** Files in the git directory map to `head-changed` (HEAD), `refs-changed` (refs, packed-refs,
  config, and what the list of worktrees shows: HEAD, place and lock of the other worktrees) or `status-changed` (index,
  `info/exclude`, `info/attributes`, operation markers, HEAD and branches of a submodule, whose commit is part of the
  status); objects, logs and lock files are ignored. In a linked worktree only refs, config and the worktrees of the
  shared directory count.
- **Ignored files.** Changed working-tree paths are checked with `git check-ignore --stdin -z` through the
  repository's current runner, so the trust overrides apply; tracked files are never reported as ignored. A failed
  check, or more paths than `Burl:Watcher:MaxCheckedPaths`, counts as a status change.
- **Reading while git writes.** Files of the git directory and the working tree are opened with read, write and
  delete sharing (`SharedFileReader`). On Windows a plain read blocks deleting the file, so a refresh that read the
  rebase state while `git rebase --continue` removed it left the repository half way out of the rebase. A file that
  disappears between the check and the read counts as missing.
- **A replaced repository.** File-system events follow a directory, not its path, and so does a running `git cat-file`:
  after a repository was deleted and cloned again, nothing would report changes and every old version would look missing.
  The watcher therefore repeats the check of the trust decision (see Untrusted repositories) with every notification and
  every `Burl:Watcher:PollInterval`. A repository opened again gets a new watcher, and `repository-reopened` refreshes
  everything, also its trust. While a repository is missing its tab stays open and shows that; it is opened again when it
  is back, unless the path then belongs to a repository around it.
- **A drive that does not answer.** On a network drive without a connection even the question whether a file exists
  blocks its thread, for minutes or until the drive is back, and nothing can cancel it. That question comes before every
  request about a repository, so one such drive once took all threads of the thread pool, and with them the other
  repositories. `DriveLook` therefore asks once at a time on threads of its own (`BlockingThreads`), and nobody waits
  longer than `Burl:Git:DriveTimeout` (10 s, enough for a sleeping disk to start): the request then fails with
  `drive-not-responding`, the next ones fail at once, and the watcher opens the repository again when the drive is back.
  Lists of repositories wait half a second and then count the repository as existing. Watching starts on such threads
  too, and neither closing the tab nor the end of the program waits for it.
- **Debounce.** 300 ms after the last event, at most 1 s after the first one of a burst (`Burl:Watcher`).
- **Watching starts with opening.** Opening a repository, also restoring the active tab, starts its watcher for
  `Burl:Watcher:WarmUp` (10 s), in which the frontend subscribes. The views read while the watcher already runs, so
  they need not read everything again once they have subscribed.
- **Stream.** Server-sent events; the first event is `ready`, sent when the watcher reports every later change. On every
  `ready`, the first one and those after a lost connection, the frontend refreshes the whole repository, because
  nothing reports the changes made before it. `status-changed` invalidates the
  working-tree queries; `refs-changed` and `head-changed` invalidate every query of the repository. A paged history
  first drops the pages past the commits on screen, because every page left is one more `git log`. Event streams
  end when the application stops, because the graceful shutdown of Kestrel waits for open responses.
- **An answer newer than the change stays.** Every event says how long ago its last change happened (`changedMsAgo`, a
  duration, because the clocks of the two sides differ). The frontend knows when it asked for each answer
  (`api/reads.ts`), and one asked for after the change has seen it. Without this, a commit or a checkout was read twice:
  after the command, and again when the watcher reported the same change.
- **Views do not read again what events announce.** Status, refs, history, diffs and files at a revision stay fresh until
  an event (`changesWithEvents` in `api/events.ts`), so switching between views starts no git. Everything else (the
  submodules, the commit message template, pull requests, …) is read again when its view is shown, because it also
  depends on files outside the repository or on a server. An event says whether the watcher reports every change
  (`reportsEveryChange`). It does not on a server, on a file system that does not report what other computers or systems
  change (`ChangeNotifications` lists those that do) and after a watch failure; then, and while the stream is lost, every
  view reads again when it is shown. The status is also read whenever the window is shown again, since it depends on the
  user's own config and ignore file too.
- **Relative times follow the clock.** `5m ago` is updated every minute (`ui/useNow.ts`), not with the next answer.
- **Reads do not queue up.** When changes come faster than git answers (a rebase in a terminal, a large working tree),
  a running fetch of an event ends first, and all changes meanwhile cause one more. Cancelling it for every event would
  show nothing until the changes stop, and starting one per event leaves a queue of `git status` that runs long after
  the last change. A refresh after an action of the user restarts the running fetches instead. Every query whose git
  can take long passes its `AbortSignal` to the request, so a fetch that is restarted, or whose view is gone, ends its
  git process.
- **One status for all views.** The status strip, the list of changes, the history and the operation banner share one
  answer with the branch, the operation in progress, the counts and the entries. Separate reads would run the same
  `git status` more than once after every change, which is what takes longest in a large working tree.
- **Watch limits.** On Linux the runtime reports an exhausted inotify limit as an `IOException` whose HResult is the
  errno (ENOSPC for watches, EMFILE for instances). The `watch-failed` event carries the setting, its current value
  and the `sysctl` commands; the UI shows them and refreshes the repository whenever the window regains focus. The
  repository is opened again, and so watched again, once the limit no longer stands in the way: every
  `Burl:Watcher:PollInterval` the watcher tries whether it gets an inotify instance, or reads whether the limit of
  watches was raised. It does not try the watches out, because an attempt would take all that are left from the
  other programs. A watcher whose directory was deleted keeps its inotify instance until Burl ends: .NET's
  `FileSystemWatcher` does not give it back when the directory is gone before the watcher is disposed.

## Command line

- **`burl diff`** follows git's argument forms: `--staged`/`--cached`, one revision, `--` before paths.
  Without `--`, arguments are revisions until the first one that is not, like git; one that is both a commit and an
  existing path is refused as ambiguous. Any other git option (`--stat`, `-w`, …) is refused by name, never ignored.
  `<a>..<b>` and `<a>...<b>` open the Compare view (an empty side is HEAD, also in a bare repository); it shows all
  files of two commits, so paths and `--staged` are refused with a range, and three-dot is refused for unrelated
  histories. Two separate revisions and `--staged <rev>` are refused with a message naming the form that works.
- **`burl log` and `burl show`** follow `git log` and `git show`. `burl log` takes revisions, `^rev` exclusions and
  `a..b` / `a...b` ranges (HEAD when none, as in git) and paths; a path before `--` must exist, one after it need
  not, so the history of a deleted file can be asked for. In a bare repository every argument before `--` is a
  revision. The revisions travel as typed and the History view resolves them, like the branch filter it shows them
  in. `burl show [<rev>]` takes one commit: the History view lists from that commit (its full id) with its detail
  open. A range is refused with a pointer to `burl log`; paths and further revisions are refused.
- **`burl log -L` and `burl blame`** open the Files view. `-L` takes git's line-number forms (`<start>,<end>`,
  `<start>,+<count>`, `<end>,-<count>`, a missing start or end, a reversed range); `/regex/` and `:funcname:` are
  refused by name. With `-L`, at most one revision is taken (the Files view follows lines from one commit) and
  paths are refused, as git refuses pathspecs with `-L`. The file is relative to the current directory and must be a
  file at that commit; the start must be within it and the end is clamped to it, as git does.
  `burl blame <file>[:<line>]` annotates a file of HEAD; a trailing `:<digits>` is the line unless the whole
  argument is a file of HEAD, so a file named `notes:2` still opens.
- **`burl difftool <old> <new> [<name>]`** is a tool for `git difftool`, which writes temporary files, waits for its tool
  and then deletes them. So it takes no part in the single instance: each call is its own process with its own window
  until that window is closed, or **Done** or `Ctrl+W` is pressed; on Windows `burl.exe` waits for the `burlw.exe` it
  starts. The files are read only from the command line of that launch (`/api/difftool`), shown read-only and compared by
  the same `git diff --no-index` as an edited buffer, in the root directory, where no repository's config applies. It
  runs beside a Burl that may be open, so it writes neither the settings nor the app state: a changed layout or
  whitespace mode holds until the window closes. It does not check for updates. Directories (`--dir-diff`) are refused.
- **`burl <path> <command>`** runs the command in that directory, as `git -C` does. The path must be a directory on this
  computer; `burl difftool` takes none.
- **Many paths.** The paths of `burl log` and `burl diff` are part of the view's address, so the server takes request
  lines of 1 MiB instead of Kestrel's 8 KiB. A view whose address is longer than 16 KiB is restored without its query.
- **Errors at the start** are one line on stderr, and a message box for `burlw.exe`, which has no console; an unexpected one
  adds where it happened. Without a display GTK would end the process on its own, so it is asked first, and without a
  browser to start `--browser` prints the address to open.
- **Validation in the launching process.** The repository of the current directory is opened under its trust
  decision; revisions resolve with `git rev-parse --verify <rev>^{commit}` and paths, relative to the current
  directory (`git rev-parse --show-prefix`), must exist in the working tree, the index or the compared commit.
  Errors go to stderr with exit code 1, before a window opens or anything is forwarded.
- **Target.** The launch request carries the resolved commit id, the revision as typed and repository-relative
  paths. The UI turns it into the Changes view's query string (`?rev=&label=&path=&staged=1`), so a reload keeps it.
  `burl log` and `burl show` carry a history target instead, which becomes the History view's query string
  (`?ref=&path=&commit=`); `burl blame` and `burl log -L` carry a Files target, which becomes the Files view's
  (`?rev=&path=&tab=annotate|lines&line=&end=`).
  `burl diff <rev>` lists `git diff --name-status -z -M <rev>` (untracked files are not included, as in git) and
  diffs each file from that commit to the working tree.
- **Shell completion.** Hand-written scripts for zsh, bash and PowerShell in `src/Burl.Host/Cli/Completion/`,
  embedded in the executable and printed by `burl completion <shell>`. Revisions come from
  `git for-each-ref` (branches, tags, remote branches) plus `HEAD`; paths use the shell's own file completion.
  The zsh script works from `fpath` (autoload) and when sourced after `compinit`. A unit test fails when a visible
  command or option is missing from any script; `tests/completion/` drives each script in its real shell (zsh
  through `zpty`, bash through the completion function, PowerShell through `TabExpansion2`) on a fixture
  repository. PowerShell offers files for the value of `--port`, because a native completer that returns nothing
  falls back to file completion. The value of `-L` completes the file after the colon; bash reads it from the
  command line because `:` breaks words there, and PowerShell hands an unquoted value only its part after the last comma,
  because `3,5:file` parses as an array there.

## External editor

- **Resolution order.** The `Editor` section of `settings.json` (a preset id or a custom command template), then
  `$VISUAL` and `$EDITOR` when they name a known GUI editor, then the first installed GUI editor (Visual Studio
  Code, Zed, Sublime Text, Kate, GNOME Text Editor), then the system default application. A configured editor that
  is missing is reported, never replaced by another one. `GET /api/editor` shows the result for the settings UI.
- **Templates.** `{file}` and `{line}` are replaced inside words; words are split on whitespace, quotes group a
  word and backslashes are literal. The result is an argument list, never a shell command. Any other editor works
  through a custom template, for example `my-editor --line {line} {file}`.
- **Detection.** Launchers on `PATH` (absolute entries only: the current directory is often a repository), the
  standard install locations on Windows and the Flatpak exports on Linux. On Windows only `.exe` and `.com` files
  are started: a batch file passes its arguments through `cmd.exe`, which cannot carry arbitrary file names safely.
- **Terminal editors** (Vim, Neovim, Helix, nano, Emacs) run in the terminal command of the settings (with a
  `{command}` word) or a detected one: `xdg-terminal-exec`, Ptyxis, GNOME Console, GNOME Terminal, Konsole (first
  on KDE), Xfce Terminal, `x-terminal-emulator`. On Windows the editor is started through the shell and gets a
  window of the system's default terminal (Windows Terminal on Windows 11).
- **System default application.** `xdg-open` or `ShellExecute`, without line positioning. It never opens a file that
  it would run: on Windows extensions in `PATHEXT` and other program and shortcut types, on Linux executable files
  and `.desktop` files, also behind a symlink. Such files need a configured editor.
- **Line.** The new-side line of the current change in the diff viewer, else of the first change. The toolbar button
  and F4 open the file; they are shown when the file exists in the working tree.

- **Open containing folder.** `POST /api/repos/{id}/open-folder` opens the folder that holds a working-tree file or
  directory: Explorer through `ShellExecute` on Windows (a directory is always opened, never run), `xdg-open` with the
  folder as one argument on Linux. The path is resolved like an editor path, so it cannot leave the working tree;
  opening the folder that contains an entry, not the entry itself, keeps a directory link from leading outside.

## Lists

- **One set of keys.** Every list moves with the arrows and J/K, Page Up/Down, Home and End (`ui/listKeys.ts`); with
  nothing selected, down starts at the first row and up at the last. Dialog lists keep J and K for typing.
- **Copy.** `Ctrl+C` in a focused list (command `list.copy`, scope `list`, changeable in the settings) copies the
  commit id of a commit or stash, the name of a branch or tag, the path of a file, worktree or submodule.
- **Context menus.** Commits: copy the id or the subject. Files of the changes, of a commit, stash or comparison and of
  the tree: copy the path, open the working-tree file in the external editor, open its folder. The context menu key
  and Shift+F10 open the menu of the selected row. A failed action stays above the list until it is dismissed.

## Installation and integration

- **Velopack** (`Velopack` package and the `vpk` tool, same version, pinned in `Directory.Packages.props` and
  `dotnet-tools.json`). `VelopackApp.Build()…Run()` is the first statement of `Main`, so install, update and
  uninstall runs end before any window or server starts.
- **Two executables on Windows.** `burl.exe` (console subsystem) is the command on `PATH`: it prints help, errors and
  completion scripts and returns exit codes; a window launch from it starts `burlw.exe` with the same command line
  and returns at once. `burlw.exe` (GUI subsystem, a second app host for `burl.dll` made by the SDK's `CreateAppHost`
  task) is Velopack's main executable, the target of the Start menu shortcut and the folder context menu, and what
  an update restarts, so none of them opens a console window; it shows launch errors in a message box. Linux has one
  `burl`.
- **Windows hooks** (after install, after update, before uninstall) work only under the current user's registry: the directory of
  `burl.exe` is added to or removed from the user `PATH` (its value kind is kept, so `%VARIABLES%` stay unexpanded,
  and running programs are told with `WM_SETTINGCHANGE`), and "Open in Burl" is registered for folders and folder
  backgrounds (`HKCU\Software\Classes\Directory\shell` and `Directory\Background\shell`). After an update they run again,
  and Start menu and desktop shortcuts that still point at `burl.exe` are pointed at `burlw.exe`.
- **Linux** (`burl --integrate` / `--unintegrate`, for the AppImage only; hidden from help and completion, documented
  in the README): a `~/.local/bin/burl` link to the AppImage (anything else with that name is neither replaced
  nor removed; the link is known by its target, this AppImage or the one the menu entry starts), the icon under `hicolor`, a menu entry that also offers Burl for folders (`MimeType=inode/directory`),
  a Nautilus script "Open in Burl" (Nautilus lists scripts in its Scripts submenu) and a Dolphin service menu. All of
  them point at the AppImage path, which Velopack updates in place.
- **Updates** come from the GitHub releases of the public repository (`Burl:Updates:RepositoryUrl`, no token). An
  installed build checks in the background at startup and every `Burl:Updates:CheckInterval` (6 hours) unless the
  `checkForUpdates` preference is off; a development build never checks. A found release is only offered (banner
  "Version X is available"): it is downloaded when the user chooses "Restart to update", after the unsaved-changes
  dialog, and the Velopack updater applies it once Burl has exited and starts Burl again. The updater waits for that
  only a minute, and closing Burl waits for a running write, whose hooks may take longer; so starting the updater is the
  last thing Burl does. The status is `GET /api/app/update`, and every change is announced as the `update-changed` app
  event. The user can also check at any time ("Check for updates", also when the background check is off); the same bar
  shows the answer, wherever the check was started, and offers a postponed version again. A check that failed in the
  background is only logged. A check that the user starts waits for one that is already running, so a check ends after
  `Burl:Updates:CheckTimeout` (30 seconds). "Restart to update" ends a running check and installs the version it named,
  whatever that check would have found.
- **Linux minimum: glibc 2.38** (Debian 13, Ubuntu 24.04, current Fedora). The window library's native part from
  NuGet is built against it, and Burl ships it unchanged rather than building its own. CI runs the AppImage's window
  smoke test in a clean `debian:13` container with only the documented runtime packages
  (`scripts/appimage-smoke-test.sh`).
- **CI on Windows** (`ci.yml`) is what a pull request waits for, because processes and the system drive are slow there.
  The Core tests, thousands of which start git, therefore share four Windows runners (`scripts/test-part.sh` gives each a
  part of the test classes), the browser tests two, and NuGet packages are kept on the drive of the workspace
  (`.github/actions/setup`). Temporary files stay on the system drive: on the other one git was sometimes denied access
  to a file that the tests only read. Checks whose result does not depend on the system (`dotnet format`, vulnerable
  packages) run only on Linux.
- **Releases** (`release.yml`, on a `vX.Y.Z` tag): the tagged commit must have passed the CI of `main`, which always
  runs every check, so the tests do not run a second time; it must also list the version in `CHANGELOG.md`
  (`pnpm changelog vX.Y.Z`, merged before tagging, since `main` takes changes only through pull requests). The command
  prepends only the unreleased section, so earlier sections stay as they were merged. Each platform is published and
  packed on its own runner (`scripts/build.sh`, `scripts/pack.sh`) against the previous release for delta packages;
  the GitHub release is then created as a draft with the Linux packages and published once the Windows packages are
  added, so it never appears half-uploaded. Its notes are the version's section of `CHANGELOG.md` as it was reviewed: a
  squash merge leaves git-cliff one line, which says too little about a large pull request.

## GitHub

- **Links:** the repository on github.com is taken from `origin`, else the first remote whose URL points to
  github.com (https, ssh, `git@github.com:` and `ssh.github.com` forms). Commit, file and issue pages open through
  `POST /api/app/open-web-page`, which accepts only https URLs on github.com at the default port without user info.
- **Sign-in:** Burl's own sign-in uses the OAuth device flow of a GitHub App (`Burl:GitHub:ClientId`; without it the
  sign-in of the GitHub CLI is the only one). The user enters a code on github.com while the backend polls at the
  interval GitHub sets (`slow_down` adds five seconds). The device flow needs no client secret, and neither does
  renewing its expiring user tokens with the refresh token, so nothing secret ships with Burl.
- **Token order:** Burl's own sign-in, else `gh auth token --hostname github.com` unless the user signed out. Without an
  account the settings look again each time they are shown, so a `gh auth login` meanwhile is found. A token
  GitHub refuses is forgotten, and so is a sign-in whose refresh token GitHub refuses (`bad_refresh_token`); after any
  other failed renewal it is kept and tried again. A renewal goes on when the request that needed it is aborted,
  because a refresh token works once. Tokens stay in the backend; the UI sees only the login and where the token comes from.
- **Credential store:** the Windows Credential Manager (a generic credential of the user), the freedesktop Secret
  Service through `secret-tool` on Linux with the secret on standard input, else memory for the run, which the
  settings say. Helper programs are found by absolute `PATH` entries only and run without a shell.
- **Data** comes from the GraphQL API with the account's token, variables only (commit ids, owner, name, numbers),
  never spliced into the query text. The checks of the visible rows are asked about in chunks of 50 commits, one
  request per chunk, and cached by TanStack Query outside the repository's keys so repository changes do not refetch
  them. GitHub counts the checks itself (`checkRunCountsByState`); only the first 30 are read, to find the run to link to.
  GitHub announces no changes, so its data is asked for again when a view or the window is shown and the answer is older
  than a minute, when the user comes back to the window after more than ten seconds, every minute while checks run or
  GitHub cannot be reached, and after a fetch, pull or push in Burl (`gitHubQuery`). Another account
  drops all of it. Issue details load when the pointer reaches the reference. A check run links to its workflow run, else its
  details page, on github.com only; otherwise to the commit's checks page.
- **Pull requests:** the Pull requests view (`Ctrl+7`, on the rail only for a repository on GitHub) lists the open
  pull requests, 50 most recently updated, and the selected one's reviews (latest opinionated review per reviewer)
  and all checks of its last commit, failed ones first (100 per request). It is read by its number, so the current
  branch's pull request also shows when it is merged or closed. The current branch's pull request is found by the upstream's branch name when
  the upstream is on the GitHub remote, else the local name, among pull requests from this repository (not forks):
  the open one, else the one updated last. Compare shows `base...head` by commit id when both commits are in the local
  repository (checked through the repository's `cat-file --batch-check`); Burl never fetches for it.
- **Rate limits:** once GitHub reports the limit used up (`x-ratelimit-remaining: 0`, a `RATE_LIMITED` error, or
  `Retry-After`), every query fails at once with 429 `github-rate-limited` and the reset time until then, without
  being sent. The UI shows no checks meanwhile.
- **Requests** carry the User-Agent `Burl` and nothing about the user or the machine. `Burl:GitHub:Enabled=false`
  turns every GitHub request, the GitHub CLI and the credential store off.

## End-to-end tests

Playwright drives the release build in browser mode. The hidden `--print-start-url` option serves without opening
a browser and prints the start URL with the session token, which the test opens. Each test gets a copy of the fixture
repository (`scripts/make-fixture-repo.sh`) and points `Burl__Paths__ConfigDirectory` and
`Burl__Paths__StateDirectory` at a temp directory and `GIT_CONFIG_GLOBAL` at a file in it, so it never touches the
settings of the user or of their git, and sets `Burl__GitHub__Enabled=false`, so it never reads the GitHub CLI's or the keyring's sign-in. After a test the
fixture closes the open repositories through the API (ending their git processes), terminates Burl and waits for
its exit before deleting the temp directory: Windows keeps a directory in use while any process holds a handle in it.
Tests that open files externally configure a stand-in editor (Node with a script that records its arguments) and
check `GET /api/editor` first, so a test never starts an editor installed on the machine.
The browser is Playwright's headless shell on both systems. On Windows it is installed without `--with-deps`, which
would add Media Foundation to the runner: that takes minutes, and only audio and video need it.
On CI an assertion waits up to 10 s instead of Playwright's 5 s: the shared runners (Windows above all) run two
workers beside two Burl processes, and the first load of the editor chunk alone can take longer than 5 s there.
A preference shows at once and saves in the background, so a test that reloads the page waits for the save
(`preferencesSaved`) first.
