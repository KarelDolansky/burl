using System.Collections.Frozen;

namespace Burl.Core.Git;

/// <summary>
/// The v1 allowlist: only commands that read the repository. Anything else throws before a process starts.
/// This is a safety net under every caller and is never bypassed.
/// </summary>
public static class ReadOnlyCommandPolicy
{
    private static readonly FrozenSet<string> PlainSubcommands = FrozenSet.Create(
        StringComparer.Ordinal,
        "status",
        "diff",
        "log",
        "show",
        "cat-file",
        "ls-tree",
        "ls-files",
        "blame",
        "check-ignore",
        "check-attr",
        "for-each-ref",
        "rev-parse",
        "rev-list",
        "merge-base",
        "version");

    /// <summary>Subcommands allowed only with one fixed read-only action.</summary>
    private static readonly FrozenDictionary<string, string> RestrictedSubcommands = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["hash-object"] = "--",
        ["reflog"] = "exists",
        ["sparse-checkout"] = "check-rules",
        ["stash"] = "list",
        ["submodule"] = "status",
        ["worktree"] = "list",
        ["var"] = "GIT_COMMITTER_IDENT",
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>Reads which branch HEAD is on. The only form of <c>symbolic-ref</c> allowed, because others move HEAD.</summary>
    private static readonly string[] CurrentBranch = ["symbolic-ref", "--quiet", "HEAD"];

    /// <summary>Follows all objects. The only form of <c>fsck</c> allowed, because another one writes the objects that it finds.</summary>
    private static readonly string[] Check = ["fsck", "--connectivity-only", "--name-objects", "--no-dangling", "--no-progress"];

    private static readonly string[][] FixedCommands = [CurrentBranch, Check];

    /// <summary>Read where git pushes to and fetches from. The only forms of <c>remote</c> allowed, with the name of one, because others change the configuration.</summary>
    private static readonly string[][] Addresses = [["remote", "get-url", "--push", "--all"], ["remote", "get-url", "--all"]];

    /// <summary>Options that write files or run programs, rejected in any allowed command (before <c>--</c>).</summary>
    private static readonly string[] ForbiddenOptionPrefixes = ["--output", "--ext-diff", "--textconv", "--filters", "--exec", "--ignore-submodules"];

    private static readonly FrozenSet<string> ConfigReadOptions = FrozenSet.Create(
        StringComparer.Ordinal,
        "--get",
        "--list",
        "--show-origin",
        "--show-scope",
        "--null",
        "-z",
        "--includes",
        "--type=path",
        "--local",
        "--global",
        "--system",
        "--worktree");

    /// <summary>
    /// Added to every command that compares the working tree. Without it git runs <c>git status</c> inside each
    /// submodule work tree, under the submodule's own config, which the trust check of the superproject does not read
    /// and whose commands <c>-c</c> overrides do not reach. Submodule commits are still compared; a submodule is
    /// examined under its own trust decision when it is opened as a repository.
    /// </summary>
    public const string IgnoreDirtySubmodules = "--ignore-submodules=dirty";

    /// <summary>Subcommands that may look into submodule work trees, which get <see cref="IgnoreDirtySubmodules"/>.</summary>
    public static bool ScansWorkingTree(string subcommand) => subcommand is "status" or "diff";

    /// <summary>
    /// Subcommands whose content output must never pass through external diff drivers or textconv filters. <c>stash list</c>
    /// is <c>git log -g</c> and takes its options.
    /// </summary>
    public static bool NeedsNoExternalDiff(string subcommand) => subcommand is "diff" or "show" or "log" or "stash";

    /// <summary>Subcommands allowed with one fixed action (<c>stash list</c>); options follow the action.</summary>
    public static bool HasAction(string subcommand) => RestrictedSubcommands.ContainsKey(subcommand);

    /// <exception cref="GitCommandNotAllowedException">The command could modify the repository or run a program.</exception>
    public static void Validate(GitRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var arguments = request.Arguments;
        var subcommand = arguments[0];

        if (PlainSubcommands.Contains(subcommand))
        {
            RejectForbiddenOptions(request);
            return;
        }

        if (RestrictedSubcommands.TryGetValue(subcommand, out var action))
        {
            if (arguments.Count < 2 || !string.Equals(arguments[1], action, StringComparison.Ordinal))
            {
                throw NotAllowed(request, $"only 'git {subcommand} {action}' is allowed");
            }

            RejectForbiddenOptions(request);
            return;
        }

        if (FixedCommands.FirstOrDefault(command => command[0] == subcommand) is { } only)
        {
            if (!arguments.SequenceEqual(only, StringComparer.Ordinal))
            {
                throw NotAllowed(request, $"only 'git {string.Join(' ', only)}' is allowed");
            }

            return;
        }

        if (subcommand == "remote")
        {
            if (arguments[^1].StartsWith('-') || !Addresses.Any(form => arguments.SkipLast(1).SequenceEqual(form, StringComparer.Ordinal)))
            {
                throw NotAllowed(request, $"only {string.Join(" and ", Addresses.Select(form => $"'git {string.Join(' ', form)}'"))} with the name of a remote are allowed");
            }

            return;
        }

        if (subcommand == "config")
        {
            ValidateConfig(request);
            return;
        }

        throw NotAllowed(request, $"'{subcommand}' is not a read-only command");
    }

    private static void ValidateConfig(GitRequest request)
    {
        var options = request.Arguments.Skip(1).Where(a => a.StartsWith('-')).ToList();
        var values = request.Arguments.Skip(1).Where(a => !a.StartsWith('-')).ToList();

        var unknown = options.FirstOrDefault(o => !ConfigReadOptions.Contains(o) && !WriteCommandPolicy.IsSettingsAside(o));
        if (unknown is not null)
        {
            throw NotAllowed(request, $"config option '{unknown}' is not allowed");
        }

        var get = options.Contains("--get");
        var list = options.Contains("--list");
        if (get == list)
        {
            throw NotAllowed(request, "config needs exactly one of --get or --list");
        }

        if ((get && values.Count != 1) || (list && values.Count != 0))
        {
            throw NotAllowed(request, "config --get takes one key and config --list takes none");
        }
    }

    private static void RejectForbiddenOptions(GitRequest request)
    {
        foreach (var argument in request.Arguments.Skip(1))
        {
            if (argument == "--")
            {
                return;
            }

            if (ForbiddenOptionPrefixes.Any(prefix => argument.StartsWith(prefix, StringComparison.Ordinal)))
            {
                throw NotAllowed(request, $"option '{argument}' is not allowed");
            }
        }
    }

    private static GitCommandNotAllowedException NotAllowed(GitRequest request, string reason) =>
        new($"Refused to run {request}: {reason}. Burl only runs read-only git commands.");
}
