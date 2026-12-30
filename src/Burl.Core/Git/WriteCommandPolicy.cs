using System.Collections.Frozen;
using Burl.Core.GitSettings;

namespace Burl.Core.Git;

/// <summary>
/// The allowlist of commands that change or create a repository. Every write is one exact command shape: fixed options, then
/// a fixed number of values (branch names, commits) that never start with <c>-</c>, or
/// <c>--pathspec-from-file=- --pathspec-file-nul</c> with at least one path on standard input where the operation takes
/// paths (without any, git would change all files). Anything else throws before a process starts. Read requests
/// are checked by <see cref="ReadOnlyCommandPolicy"/>; this list never widens it.
/// </summary>
public static class WriteCommandPolicy
{
    /// <summary>The arguments of a command that takes its paths from <see cref="GitRequest.StandardInputPaths"/>.</summary>
    public static IReadOnlyList<string> PathArguments { get; } = ["--pathspec-from-file=-", "--pathspec-file-nul"];

    /// <summary>
    /// A file in the git directory that an index is written to before it replaces the damaged one: this and a number that no other
    /// repair has, so that nothing left over from an interrupted one is in the way.
    /// </summary>
    public const string IndexAsidePrefix = "burl-index-";

    /// <summary>The option that names it.</summary>
    public const string IndexOutput = "--index-output=";

    /// <summary>A copy of a config file in Burl's own directory, on which a change is tried: this and a number that no other has.</summary>
    public const string SettingsAsidePrefix = "burl-settings-";

    /// <summary>The option that names it. git writes to no other config file.</summary>
    public const string SettingsFile = "--file=";

    private static readonly FrozenDictionary<string, WriteCommandShape[]> Shapes = new Dictionary<string, WriteCommandShape[]>(StringComparer.Ordinal)
    {
        // Stage paths as they are in the working tree, deletions included.
        ["add"] = [new(["--all"], TakesPaths: true), new(["--all", "--sparse"], TakesPaths: true), new(["--all", "--force"], TakesPaths: true), new(["--update"], TakesPaths: true)],

        // Unstage paths: the index entries go back to HEAD (removed before the first commit). HEAD does not move.
        // Move the branch to a commit: the index and the working tree stay (--soft), or only the working tree (--mixed),
        // or the files the commits changed go back too (--keep: git refuses when that would lose local changes, unlike --hard).
        ["reset"] =
        [
            new(["--quiet"], TakesPaths: true),
            new(["--quiet", "--soft"], TakesPaths: false, Values: 1),
            new(["--quiet", "--mixed"], TakesPaths: false, Values: 1),
            new(["--quiet", "--keep"], TakesPaths: false, Values: 1),
        ],

        // Write an index with the files of the last commit, or an empty one before the first commit, beside the damaged one, which
        // the repair then replaces under its lock. No files are changed.
        ["read-tree"] = [new(["HEAD"], TakesPaths: false, WritesIndexAside: true), new(["--empty"], TakesPaths: false, WritesIndexAside: true)],

        // Take paths marked with add --intent-to-add out of the index. reset would bring back a staged deletion of them.
        ["rm"] = [new(["--quiet", "--cached"], TakesPaths: true)],

        // Record the times of files that did not change, which reset --keep takes for local changes otherwise.
        ["update-index"] = [new(["-q", "--refresh"], TakesPaths: false)],

        // Run the filters of contents, given on standard input or as one name and object. It changes nothing, but starts the programs of the config.
        ["cat-file"] =
        [
            new(["--batch", "--filters"], TakesPaths: false),
            new(["--filters", "--path"], TakesPaths: false, Values: 2, FirstValueIsOptionArgument: true),
        ],

        // Discard unstaged changes: the working-tree files go back to the index.
        ["restore"] = [new(["--worktree"], TakesPaths: true)],

        // Stage or unstage selected lines: a patch from standard input, built from git's own diff, applied to the
        // index only (never to the working tree).
        ["apply"] =
        [
            new(["--cached", "--unidiff-zero", "--whitespace=nowarn", "-"], TakesPaths: false),
            new(["--cached", "--unidiff-zero", "--whitespace=nowarn", "--reverse", "-"], TakesPaths: false),
        ],

        // Branches: switch to one (git refuses when local changes would be lost), detach at a commit, create one at a
        // start point (tracking a remote branch or not) and switch to it or not, delete one (refused while unmerged unless forced), rename one.
        ["switch"] =
        [
            new(["--quiet", "--no-guess"], TakesPaths: false, Values: 1),
            new(["--quiet", "--detach"], TakesPaths: false, Values: 1),
            new(["--quiet", "--no-track", "--create"], TakesPaths: false, Values: 2),
            new(["--quiet", "--track", "--create"], TakesPaths: false, Values: 2),
        ],
        ["branch"] =
        [
            new(["--no-track"], TakesPaths: false, Values: 2),
            new(["--track"], TakesPaths: false, Values: 2),
            new(["--delete"], TakesPaths: false, Values: 1),
            new(["--delete", "--force"], TakesPaths: false, Values: 1),
            new(["--move"], TakesPaths: false, Values: 2),
            new(["--move", "--force"], TakesPaths: false, Values: 2, ValuesDifferInCase: true),
        ],

        // Network: progress on standard error and submodules never visited (their config is not part of the trust check).
        // Fetch one remote or all of them; in the background without writing FETCH_HEAD, which a pull in a terminal may
        // be about to read, and without deleting tags, optionally only with the refspecs on standard input. A pull is a
        // fetch and then a merge or rebase of what it brought. Push one branch to an explicit destination (porcelain
        // status on standard output), optionally setting the upstream, and optionally replacing the remote branch, but
        // only when it is still where this repository last saw it and that commit is part of the local branch.
        ["fetch"] =
        [
            new(["--progress", "--no-recurse-submodules"], TakesPaths: false, Values: 1),
            new(["--progress", "--no-recurse-submodules", "--all"], TakesPaths: false),
            new(["--quiet", "--no-recurse-submodules", "--no-write-fetch-head", "--no-prune-tags", "--all"], TakesPaths: false),
            new(["--quiet", "--no-recurse-submodules", "--no-write-fetch-head", "--no-prune-tags"], TakesPaths: false, Values: 1),
            new(["--quiet", "--no-recurse-submodules", "--no-write-fetch-head", "--no-prune-tags", "--refmap=", "--stdin"], TakesPaths: false, Values: 1),
            // The objects on standard input that a partial clone does not have.
            new(["--quiet", "--no-tags", "--no-recurse-submodules", "--no-write-fetch-head", "--filter=blob:none", "--stdin"], TakesPaths: false, Values: 1),
        ],
        ["push"] =
        [
            new(["--progress", "--porcelain", "--no-recurse-submodules"], TakesPaths: false, Values: 2),
            new(["--progress", "--porcelain", "--no-recurse-submodules", "--set-upstream"], TakesPaths: false, Values: 2),
            new(["--progress", "--porcelain", "--no-recurse-submodules", "--force-with-lease", "--force-if-includes"], TakesPaths: false, Values: 2),
            new(["--progress", "--porcelain", "--no-recurse-submodules", "--set-upstream", "--force-with-lease", "--force-if-includes"], TakesPaths: false, Values: 2),
            new(["--progress", "--porcelain", "--no-recurse-submodules"], TakesPaths: false, Values: 2, HasLease: true),
            new(["--progress", "--porcelain", "--no-recurse-submodules", "--set-upstream"], TakesPaths: false, Values: 2, HasLease: true),
        ],

        // Stashes: save the local changes (with untracked files when asked), or those of the given paths, under an optional
        // message, which follows --message and so may start with '-'; apply one by its commit id (restoring what was
        // staged, or not); delete one as stash@{n}, found by its commit id right before; make a commit with the changes
        // that is in no list, and add such a commit to the list.
        ["stash"] =
        [
            new(["push"], TakesPaths: false),
            new(["push", "--include-untracked"], TakesPaths: false),
            new(["push", "--message"], TakesPaths: false, Values: 1, FirstValueIsOptionArgument: true),
            new(["push", "--include-untracked", "--message"], TakesPaths: false, Values: 1, FirstValueIsOptionArgument: true),
            new(["push", "--include-untracked"], TakesPaths: true),
            new(["push", "--include-untracked", "--message"], TakesPaths: true, Values: 1, FirstValueIsOptionArgument: true),
            new(["apply", "--quiet", "--index"], TakesPaths: false, Values: 1),
            new(["apply", "--quiet"], TakesPaths: false, Values: 1),
            new(["create"], TakesPaths: false),
            new(["drop"], TakesPaths: false, Values: 1),
            new(["store", "--quiet", "--message"], TakesPaths: false, Values: 2, FirstValueIsOptionArgument: true),
        ],

        // Write the contents of files, whose names come from standard input, right before they are stashed.
        // To repair a repository: a file as it is, or an object made again, whose content comes from standard input.
        // Without -w it stores nothing: it tells what a file of that name would be stored as, which starts the filters.
        ["hash-object"] =
        [
            new(["-w", "--stdin-paths"], TakesPaths: false),
            new(["-w", "--no-filters", "--stdin-paths"], TakesPaths: false),
            new(["-w", "-t", "blob", "--stdin"], TakesPaths: false),
            new(["-w", "-t", "tree", "--stdin"], TakesPaths: false),
            new(["-w", "-t", "commit", "--stdin"], TakesPaths: false),
            new(["--stdin", "--path"], TakesPaths: false, Values: 1, FirstValueIsOptionArgument: true),
        ],

        // Keep the changes that git puts aside for a merge (merge.autoStash) when it fails: bring back the ref that names
        // them, or delete it once they are in the list of stashes. No other ref is written.
        ["update-ref"] =
        [
            // Create a branch, which must not exist (the empty old value), when git cannot read HEAD and `branch` therefore fails.
            new([], TakesPaths: false, Values: 2, CreatesBranch: true),
            new(["MERGE_AUTOSTASH"], TakesPaths: false, Values: 1),
            new(["-d", "MERGE_AUTOSTASH"], TakesPaths: false, Values: 1),
        ],

        // Make a branch the current one without a look at files, when git cannot read the commit that is checked out.
        ["symbolic-ref"] = [new(["HEAD"], TakesPaths: false, Values: 1)],

        // Merge a commit into the current branch with git's own message (no editor), rebase the current branch onto a
        // commit, both also as a pull does with what it fetched, rewrite its last commits by a list of steps (Burl's
        // sequence.editor puts it in place, also when it changes the rest of them), and continue, skip or abort what
        // stopped. A merge that stopped is concluded by a commit. Quitting a rebase that git did not start puts the changes
        // that it had put aside in the list of stashes.
        ["merge"] =
        [
            new(["--no-edit", "--no-stat"], TakesPaths: false, Values: 1),
            new(["--abort"], TakesPaths: false),
            new(["--progress", "--no-stat", "--autostash", "FETCH_HEAD"], TakesPaths: false),
            new(["--progress", "--no-stat", "--autostash", "--ff", "FETCH_HEAD"], TakesPaths: false),
            new(["--progress", "--no-stat", "--autostash", "--no-ff", "FETCH_HEAD"], TakesPaths: false),
            new(["--progress", "--no-stat", "--autostash", "--ff-only", "FETCH_HEAD"], TakesPaths: false),
            new(["--progress", "--no-stat", "--no-autostash", "FETCH_HEAD"], TakesPaths: false),
            new(["--progress", "--no-stat", "--no-autostash", "--ff", "FETCH_HEAD"], TakesPaths: false),
            new(["--progress", "--no-stat", "--no-autostash", "--no-ff", "FETCH_HEAD"], TakesPaths: false),
            new(["--progress", "--no-stat", "--no-autostash", "--ff-only", "FETCH_HEAD"], TakesPaths: false),
        ],
        ["rebase"] =
        [
            new(["--no-stat", "--autostash", "--onto"], TakesPaths: false, Values: 2),
            new(["--no-stat", "--no-autostash", "--onto"], TakesPaths: false, Values: 2),
            new(["--no-stat", "--rebase-merges", "--autostash", "--onto"], TakesPaths: false, Values: 2),
            new(["--no-stat", "--rebase-merges", "--no-autostash", "--onto"], TakesPaths: false, Values: 2),
            new([], TakesPaths: false, Values: 1),
            new(["--interactive", "--no-autosquash", "--empty=drop"], TakesPaths: false, Values: 1),
            new(["--interactive", "--no-autosquash", "--empty=drop", "--root"], TakesPaths: false),
            new(["--interactive", "--no-autosquash", "--empty=keep"], TakesPaths: false, Values: 1),
            new(["--interactive", "--no-autosquash", "--empty=keep", "--root"], TakesPaths: false),
            new(["--edit-todo"], TakesPaths: false),
            new(["--continue"], TakesPaths: false),
            new(["--skip"], TakesPaths: false),
            new(["--abort"], TakesPaths: false),
            new(["--quit"], TakesPaths: false),
        ],

        // A commit object with the message from standard input on top of a commit and with a tree; no ref moves. With two
        // or three parents it is a copy of a stash.
        ["commit-tree"] =
        [
            new(["-F", "-", "-p"], TakesPaths: false, Values: 2),
            new(["-F", "-"], TakesPaths: false, Values: 1, Parents: 2),
            new(["-F", "-"], TakesPaths: false, Values: 1, Parents: 3),
        ],

        // The trees of what is staged, right before the commit that would write them itself; no ref names them yet.
        ["write-tree"] = [new([], TakesPaths: false)],

        // Apply one commit on top of HEAD, or its reverse, with a message git prepares (no editor). One that stopped with
        // conflicts is concluded by a commit or aborted; one of several commits, started elsewhere, continues with the rest.
        ["cherry-pick"] =
        [
            new([], TakesPaths: false, Values: 1),
            new(["--continue"], TakesPaths: false),
            new(["--skip"], TakesPaths: false),
            new(["--abort"], TakesPaths: false),
        ],
        ["revert"] =
        [
            new(["--no-edit"], TakesPaths: false, Values: 1),
            new(["--continue"], TakesPaths: false),
            new(["--skip"], TakesPaths: false),
            new(["--abort"], TakesPaths: false),
        ],

        // Tag a commit: a plain tag (never signed, which would need a message), or an annotated one with the message
        // from standard input. Delete one tag.
        ["tag"] =
        [
            new(["--no-sign"], TakesPaths: false, Values: 2),
            new(["--annotate", "--cleanup=whitespace", "--file=-"], TakesPaths: false, Values: 2),
            new(["--delete"], TakesPaths: false, Values: 1),
        ],

        // Resolve conflicted paths with one side: HEAD's version or the incoming one.
        ["checkout"] =
        [
            new(["--ours"], TakesPaths: true),
            new(["--theirs"], TakesPaths: true),
        ],

        // Create a repository: a clone of a URL or path in a directory (submodules are not cloned: each is a repository of
        // its own to trust), or an empty one.
        ["clone"] = [new(["--progress", "--no-recurse-submodules"], TakesPaths: false, Values: 2)],
        ["init"] = [new(["--quiet"], TakesPaths: false, Values: 1)],

        // Compare files only by size and modification time, in a repository that git of another system uses too. The settings
        // that the user changes are written to a copy of the file, which then takes its place.
        ["config"] =
        [
            new(["--local", "core.checkStat", "minimal"], TakesPaths: false),
            new([], TakesPaths: false, Values: 2, WritesSettingAside: true),
            new(["--unset"], TakesPaths: false, Values: 1, WritesSettingAside: true),
        ],

        // Commit the index, or replace the last commit with it, with the message from standard input. Comment lines
        // stay: only surrounding whitespace is removed, so a line starting with '#' is kept as written.
        ["commit"] =
        [
            new(["--quiet", "--cleanup=whitespace", "--file=-"], TakesPaths: false),
            new(["--quiet", "--cleanup=whitespace", "--amend", "--file=-"], TakesPaths: false),
        ],
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <exception cref="GitCommandNotAllowedException">The request is not one of the allowed write commands.</exception>
    public static void Validate(GitRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.Writes)
        {
            throw new GitCommandNotAllowedException($"Refused to run {request}: it is not marked as a write.");
        }

        if (request.IndexFile is { } index && (request.Subcommand != "update-index" || !IsIndexAside(index)))
        {
            throw new GitCommandNotAllowedException($"Refused to run {request}: it must not use another index.");
        }

        if (!Shapes.TryGetValue(request.Subcommand, out var shapes) || !shapes.Any(shape => shape.Matches(request)))
        {
            throw new GitCommandNotAllowedException($"Refused to run {request}: it is not one of the write commands Burl runs.");
        }
    }

    /// <summary>Whether a full path is one of an index aside.</summary>
    internal static bool IsIndexAside(string file) => IsAside(file, IndexAsidePrefix);

    /// <summary>Whether an option names a copy of a config file.</summary>
    internal static bool IsSettingsAside(string option) =>
        option.StartsWith(SettingsFile, StringComparison.Ordinal) && IsAside(option[SettingsFile.Length..], SettingsAsidePrefix);

    private static bool IsAside(string file, string prefix) =>
        Path.IsPathFullyQualified(file)
        && Path.GetFileName(file) is var name
        && name.StartsWith(prefix, StringComparison.Ordinal)
        && Guid.TryParseExact(name[prefix.Length..], "N", out _);

    /// <param name="Options">The options right after the subcommand, in this order.</param>
    /// <param name="TakesPaths">The options are followed by <see cref="PathArguments"/>, and standard input has the paths.</param>
    /// <param name="Values">Number of values after the options; none may be empty or start with <c>-</c>.</param>
    /// <param name="FirstValueIsOptionArgument">
    /// The last option takes the first value as its argument (<c>--message &lt;text&gt;</c>), so git never reads that
    /// value as an option and it may start with <c>-</c>; it must still not be empty.
    /// </param>
    /// <param name="ValuesDifferInCase">The two values must be the same name in different letter case.</param>
    /// <param name="Parents">Number of <c>-p &lt;commit&gt;</c> before the values; none may be empty or start with <c>-</c>.</param>
    /// <param name="HasLease">
    /// The options are followed by <c>--force-with-lease=&lt;branch&gt;:&lt;commit&gt;</c> with a full commit id, for the branch
    /// that the last value pushes under its own name. git replaces the remote branch only while it is at that commit.
    /// </param>
    /// <param name="WritesIndexAside">
    /// The options come after <c>--index-output=&lt;file&gt;</c> with a full path to a file whose name begins with <see cref="IndexAsidePrefix"/>.
    /// </param>
    /// <param name="WritesSettingAside">
    /// The options come after <c>--file=&lt;file&gt;</c> with a full path to a file whose name begins with <see cref="SettingsAsidePrefix"/>, and
    /// the first value is the key of one of the <see cref="EditableSettings"/>.
    /// </param>
    /// <param name="CreatesBranch">The first value is the full name of a branch, and an empty old value after the values makes git refuse one that exists.</param>
    private sealed record WriteCommandShape(string[] Options, bool TakesPaths, int Values = 0, bool FirstValueIsOptionArgument = false, bool ValuesDifferInCase = false, int Parents = 0, bool CreatesBranch = false, bool HasLease = false, bool WritesIndexAside = false, bool WritesSettingAside = false)
    {
        public bool Matches(GitRequest request)
        {
            var rest = request.Arguments.Skip(1).ToList();
            if (WritesIndexAside)
            {
                if (rest.Count == 0 || !rest[0].StartsWith(IndexOutput, StringComparison.Ordinal) || !IsIndexAside(rest[0][IndexOutput.Length..]))
                {
                    return false;
                }

                rest.RemoveAt(0);
            }

            if (WritesSettingAside)
            {
                if (rest.Count == 0 || !IsSettingsAside(rest[0]))
                {
                    return false;
                }

                rest.RemoveAt(0);
            }

            if (rest.Count < Options.Length || !rest.Take(Options.Length).SequenceEqual(Options, StringComparer.Ordinal))
            {
                return false;
            }

            if (HasLease)
            {
                if (rest.Count == Options.Length || !IsLease(rest[Options.Length], rest[^1]))
                {
                    return false;
                }

                rest.RemoveAt(Options.Length);
            }

            var parents = rest.Skip(Options.Length).Take(2 * Parents).ToList();
            if (parents.Count < 2 * Parents || parents.Chunk(2).Any(parent => parent is not ["-p", { Length: > 0 } id] || id[0] == '-'))
            {
                return false;
            }

            var tail = rest.Skip(Options.Length + parents.Count).ToList();
            if (tail.Count < Values || !tail.Take(Values).Select((value, index) => value.Length > 0 && (value[0] != '-' || (index == 0 && FirstValueIsOptionArgument))).All(valid => valid))
            {
                return false;
            }

            if (ValuesDifferInCase && (tail[0] == tail[1] || !string.Equals(tail[0], tail[1], StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }

            if (WritesSettingAside && !EditableSettings.Contains(tail[0]))
            {
                return false;
            }

            var first = tail.FirstOrDefault();
            tail = tail.Skip(Values).ToList();
            if (CreatesBranch)
            {
                return first is not null && first.StartsWith("refs/heads/", StringComparison.Ordinal) && tail is [""] && request.StandardInputPaths is null;
            }

            return TakesPaths
                ? tail.SequenceEqual(PathArguments, StringComparer.Ordinal) && HasPaths(request)
                : tail.Count == 0 && request.StandardInputPaths is null;
        }

        private static bool IsLease(string option, string refspec)
        {
            const string Lease = "--force-with-lease=";
            var branch = refspec[..(refspec.Length / 2)];
            return branch.StartsWith("refs/heads/", StringComparison.Ordinal)
                && refspec == $"{branch}:{branch}"
                && option.StartsWith($"{Lease}{branch}:", StringComparison.Ordinal)
                && option[(Lease.Length + branch.Length + 1)..] is { Length: 40 or 64 } commit
                && commit.All(char.IsAsciiHexDigitLower)
                && commit.Any(digit => digit != '0');
        }

        private static bool HasPaths(GitRequest request) =>
            request is { StandardInput: null, StandardInputPaths: { Count: > 0 } paths }
            && paths.All(path => path.Length > 0 && !path.Contains('\0', StringComparison.Ordinal));
    }
}
