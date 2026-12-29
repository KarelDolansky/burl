using System.Collections.Frozen;

namespace Burl.Core.Git;

/// <summary>
/// The git command line of a request, the same for every runner: global options, the request's overrides and
/// arguments, and the environment git runs with.
/// </summary>
internal static class GitCommandLine
{
    /// <summary>
    /// Placed before every subcommand. <c>diff.autoRefreshIndex=false</c>: porcelain <c>git diff</c> rewrites the index
    /// after finding stat-only changes and ignores <c>--no-optional-locks</c> while doing so. Without it the content of a diff is
    /// the same, but <c>--name-status</c> also lists the files with stat-only changes. <c>commit.verbose=false</c>: with it
    /// <c>git commit</c> cuts every message at a line that looks like its scissors line, whatever the cleanup is.
    /// </summary>
    private static readonly IReadOnlyList<string> GlobalArguments =
    [
        "--no-optional-locks",
        "-c", "core.quotepath=false",
        "-c", "color.ui=never",
        "-c", "core.pager=cat",
        "-c", "log.showSignature=false",
        "-c", "diff.autoRefreshIndex=false",
        "-c", "commit.verbose=false",
        "-c", "i18n.commitEncoding=UTF-8",
        "-c", "i18n.logOutputEncoding=UTF-8",
    ];

    /// <summary>
    /// Added on Windows. <c>core.longpaths=true</c>: paths over 260 characters are read instead of failing.
    /// <c>core.fileMode=false</c>: git on Windows sees no file as executable, and in a repository that git on Linux made,
    /// whose config says <c>true</c>, staging a script would take that away from it.
    /// </summary>
    private static readonly IReadOnlyList<string> WindowsArguments =
    [
        "-c", "core.longpaths=true",
        "-c", "core.fileMode=false",
    ];

    /// <summary>
    /// Lets git work with a bare repository, which <c>safe.bareRepository=explicit</c> (the default from git 3.0 on)
    /// refuses because of the programs its config may name; Burl runs those only once the user trusts the repository.
    /// <c>--git-dir</c> would lift the refusal too, and with it the check of who owns the repository.
    /// </summary>
    public static KeyValuePair<string, string> AnyBareRepository { get; } = new("safe.bareRepository", "all");

    /// <summary>Cancels the user's <c>diff.orderFile</c>: a missing one is a fatal error, and git reads it for <c>status</c> too.</summary>
    private static readonly IReadOnlyList<string> NoOrderFile = ["-c", "diff.orderFile=/dev/null"];

    /// <summary>
    /// Settings of the user that change the form of what a read prints, set to the form the parsers expect. Settings
    /// that only choose among correct results (<c>diff.algorithm</c>, <c>status.renames</c>) stay the user's.
    /// </summary>
    private static readonly IReadOnlyList<string> DiffOutputArguments =
    [
        "-c", "color.diff=false",
        "-c", "diff.context=3",
        "-c", "diff.dstPrefix=b/",
        "-c", "diff.interHunkContext=0",
        "-c", "diff.mnemonicPrefix=false",
        "-c", "diff.noprefix=false",
        .. NoOrderFile,
        "-c", "diff.relative=false",
        "-c", "diff.srcPrefix=a/",
        "-c", "diff.submodule=short",
        "-c", "diff.suppressBlankEmpty=false",
    ];

    /// <summary><inheritdoc cref="DiffOutputArguments" path="/summary"/> For <c>log</c> and the commands that take its options.</summary>
    private static readonly IReadOnlyList<string> LogOutputArguments =
    [
        "-c", "log.date=raw",
        "-c", "log.diffMerges=separate",
        "-c", "log.follow=false",
        "-c", "log.showRoot=true",
    ];

    /// <summary>
    /// Keeps writes out of submodules. With <c>submodule.recurse</c> a switch and a reset, also the one inside of
    /// <c>merge --abort</c>, reset the files of a submodule and drop its changes without a word, and move its HEAD away
    /// from commits that are nowhere else.
    /// </summary>
    private static readonly IReadOnlyList<string> NoSubmodules = ["-c", "submodule.recurse=false"];

    private static readonly FrozenSet<string> LogSubcommands = FrozenSet.Create(StringComparer.Ordinal, "log", "show", "stash");

    /// <summary>
    /// <c>--literal-pathspecs</c> for every subcommand that takes pathspecs: paths come from the UI and name files, so
    /// <c>*</c>, <c>?</c>, <c>[</c> and <c>:(magic)</c> are characters of the name. <c>check-ignore</c> takes plain
    /// path names, never pathspecs, and rejects the option. <c>stash</c> without paths passes its own <c>:/</c> pathspec
    /// to the commands it runs, which literal pathspecs would turn into a file name (untracked files would be stashed
    /// but not removed), so it gets the option only with paths.
    /// </summary>
    private const string LiteralPathspecs = "--literal-pathspecs";

    private static readonly FrozenSet<string> WithoutLiteralPathspecs = FrozenSet.Create(StringComparer.Ordinal, "check-ignore", "stash");

    /// <summary>Variables that would point git at another repository, index or object store than the one requested.</summary>
    private static readonly string[] RepositoryLocationVariables =
    [
        "GIT_DIR",
        "GIT_WORK_TREE",
        "GIT_INDEX_FILE",
        "GIT_OBJECT_DIRECTORY",
        "GIT_ALTERNATE_OBJECT_DIRECTORIES",
        "GIT_COMMON_DIR",
        "GIT_NAMESPACE",
        "GIT_EXTERNAL_DIFF",
    ];

    /// <summary>Overrides the context lines of a diff, also those given with <c>-U</c>.</summary>
    private const string DiffOptionsVariable = "GIT_DIFF_OPTS";

    /// <summary>Pathspec modes that would change or conflict with <c>--literal-pathspecs</c>.</summary>
    private static readonly string[] PathspecVariables =
    [
        "GIT_GLOB_PATHSPECS",
        "GIT_NOGLOB_PATHSPECS",
        "GIT_ICASE_PATHSPECS",
    ];

    /// <summary>Editors that would override <c>core.editor</c> and start without a terminal; Burl never needs one.</summary>
    private static readonly string[] EditorVariables =
    [
        "GIT_EDITOR",
        "GIT_SEQUENCE_EDITOR",
    ];

    /// <summary>Partial clones: a missing object is reported instead of fetched (git >= 2.44; older versions ignore it).</summary>
    private static readonly KeyValuePair<string, string> NoLazyFetch = new("GIT_NO_LAZY_FETCH", "1");

    /// <summary>Variables removed from the inherited environment.</summary>
    public static IEnumerable<string> RemovedVariables => RepositoryLocationVariables.Concat(PathspecVariables).Concat(EditorVariables).Append(DiffOptionsVariable);

    /// <summary>Variables every git process that reads runs with.</summary>
    public static IReadOnlyList<KeyValuePair<string, string>> Variables { get; } =
    [
        new("GIT_OPTIONAL_LOCKS", "0"),
        new("GIT_TERMINAL_PROMPT", "0"),
        new("GIT_PAGER", "cat"),
        new("LC_ALL", "C"),
        NoLazyFetch,
        // ssh and ssh-keygen ask in the user's askpass window or fail; nobody looks at a terminal (OpenSSH >= 8.4).
        new("SSH_ASKPASS_REQUIRE", "force"),
    ];

    /// <summary>The variables a request runs with. A write may download the objects it needs, or it could stop part way.</summary>
    public static IEnumerable<KeyValuePair<string, string>> VariablesOf(GitRequest request)
    {
        var variables = request.Writes ? Variables.Where(variable => variable.Key != NoLazyFetch.Key) : Variables;
        variables = request.ReflogAction is { } action ? variables.Append(new("GIT_REFLOG_ACTION", action)) : variables;
        variables = request.IndexFile is { } index ? variables.Append(new("GIT_INDEX_FILE", index)) : variables;
        variables = request.SearchEnd is { } folder ? variables.Append(new("GIT_CEILING_DIRECTORIES", folder)) : variables;
        return request.Unattended ? variables.Concat(UnattendedVariables) : variables;
    }

    /// <summary>
    /// Added for a request that is <see cref="GitRequest.Unattended"/>: no askpass program for git (an empty one counts
    /// as set and is never run) or ssh, and no window of the Git Credential Manager.
    /// </summary>
    public static IReadOnlyList<KeyValuePair<string, string>> UnattendedVariables { get; } =
    [
        new("GIT_ASKPASS", string.Empty),
        new("SSH_ASKPASS_REQUIRE", "never"),
        new("GCM_INTERACTIVE", "never"),
    ];

    /// <summary>The arguments after the git executable. <paramref name="windows"/>: git runs on Windows.</summary>
    public static IReadOnlyList<string> Arguments(GitRequest request, bool windows)
    {
        List<string> arguments = [.. GlobalArguments];
        if (windows)
        {
            arguments.AddRange(WindowsArguments);
        }

        if (request.Writes)
        {
            arguments.AddRange(NoSubmodules);
        }
        else
        {
            arguments.Add("-c");
            arguments.Add($"{AnyBareRepository.Key}={AnyBareRepository.Value}");
        }

        if (!request.Writes && ReadOnlyCommandPolicy.NeedsNoExternalDiff(request.Subcommand))
        {
            arguments.AddRange(DiffOutputArguments);
        }

        if (!request.Writes && LogSubcommands.Contains(request.Subcommand))
        {
            arguments.AddRange(LogOutputArguments);
        }

        if (request.Subcommand == "status")
        {
            arguments.AddRange(NoOrderFile);
        }

        if (request.Subcommand == "apply")
        {
            arguments.Add("-c");
            arguments.Add("apply.ignoreWhitespace=no");
        }

        if (!WithoutLiteralPathspecs.Contains(request.Subcommand) || request is { Subcommand: "stash", StandardInputPaths: not null })
        {
            arguments.Add(LiteralPathspecs);
        }

        foreach (var (key, value) in request.ConfigOverrides)
        {
            arguments.Add("-c");
            arguments.Add($"{key}={value}");
        }

        arguments.Add(request.Subcommand);
        var rest = request.Arguments.Skip(1);
        if (ReadOnlyCommandPolicy.HasAction(request.Subcommand))
        {
            arguments.Add(request.Arguments[1]);
            rest = rest.Skip(1);
        }

        if (!request.Writes && ReadOnlyCommandPolicy.NeedsNoExternalDiff(request.Subcommand))
        {
            arguments.Add("--no-ext-diff");
            arguments.Add("--no-textconv");
        }
        else if (request.Subcommand == "blame")
        {
            arguments.Add("--no-textconv");
        }

        if (ReadOnlyCommandPolicy.ScansWorkingTree(request.Subcommand))
        {
            arguments.Add(ReadOnlyCommandPolicy.IgnoreDirtySubmodules);
        }

        arguments.AddRange(rest);
        return arguments;
    }
}
