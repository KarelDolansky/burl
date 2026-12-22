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
    /// after finding stat-only changes and ignores <c>--no-optional-locks</c> while doing so; its output is the same without it.
    /// </summary>
    private static readonly IReadOnlyList<string> GlobalArguments =
    [
        "--no-optional-locks",
        "-c", "core.quotepath=false",
        "-c", "color.ui=never",
        "-c", "core.pager=cat",
        "-c", "log.showSignature=false",
        "-c", "diff.autoRefreshIndex=false",
    ];

    /// <summary>
    /// <c>--literal-pathspecs</c> for every subcommand that takes pathspecs: paths come from the UI and name files, so
    /// <c>*</c>, <c>?</c>, <c>[</c> and <c>:(magic)</c> are characters of the name. <c>check-ignore</c> takes plain
    /// path names, never pathspecs, and rejects the option. <c>stash</c> gets no paths from Burl and passes its own
    /// <c>:/</c> pathspec to the commands it runs, which literal pathspecs would turn into a file name (untracked files
    /// would be stashed but not removed).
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

    /// <summary>Variables removed from the inherited environment.</summary>
    public static IEnumerable<string> RemovedVariables => RepositoryLocationVariables.Concat(PathspecVariables).Concat(EditorVariables);

    /// <summary>Variables every git process runs with.</summary>
    public static IReadOnlyList<KeyValuePair<string, string>> Variables { get; } =
    [
        new("GIT_OPTIONAL_LOCKS", "0"),
        new("GIT_TERMINAL_PROMPT", "0"),
        new("GIT_PAGER", "cat"),
        new("LC_ALL", "C"),
        // Partial clones: a missing object is reported instead of fetched (git >= 2.44; older versions ignore it).
        new("GIT_NO_LAZY_FETCH", "1"),
    ];

    /// <summary>The arguments after the git executable. <paramref name="windows"/>: git runs on Windows.</summary>
    public static IReadOnlyList<string> Arguments(GitRequest request, bool windows)
    {
        List<string> arguments = [.. GlobalArguments];
        if (windows)
        {
            // Paths over 260 characters are read instead of failing.
            arguments.Add("-c");
            arguments.Add("core.longpaths=true");
        }

        if (!WithoutLiteralPathspecs.Contains(request.Subcommand))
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
