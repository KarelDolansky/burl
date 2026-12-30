using Burl.Core.Remotes;

namespace Burl.Core.Git;

/// <summary>One git invocation. <see cref="Arguments"/> start with the subcommand; global options are added by the runner.</summary>
public sealed record GitRequest
{
    public GitRequest(string workingDirectory, params IReadOnlyList<string> arguments)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workingDirectory);
        ArgumentNullException.ThrowIfNull(arguments);
        if (arguments.Count == 0)
        {
            throw new ArgumentException("A git request needs a subcommand.", nameof(arguments));
        }

        WorkingDirectory = workingDirectory;
        Arguments = arguments;
    }

    public string WorkingDirectory { get; }

    public IReadOnlyList<string> Arguments { get; }

    /// <summary>
    /// The request changes the repository: it is checked against <see cref="WriteCommandPolicy"/> instead of
    /// <see cref="ReadOnlyCommandPolicy"/>. Only <see cref="Writing.WriteSession"/>,
    /// <see cref="Writing.RepositoryCreator"/> and <see cref="GitSettings.SettingsTrial"/> set it.
    /// </summary>
    public bool Writes { get; init; }

    /// <summary><c>-c key=value</c> pairs placed before the subcommand (for example the untrusted-repository overrides).</summary>
    public IReadOnlyList<KeyValuePair<string, string>> ConfigOverrides { get; init; } = [];

    /// <summary>
    /// Nobody is there to answer: credential helpers, git and ssh must fail instead of asking, also in a window of
    /// their own (<see cref="GitCommandLine.UnattendedVariables"/>).
    /// </summary>
    public bool Unattended { get; init; }

    /// <summary>
    /// The folder where git ends its search for the repository, without looking in it: whatever lies there or above is another
    /// one. <see langword="null"/> lets git look everywhere, as for a folder whose repository is not known yet.
    /// </summary>
    public string? SearchEnd { get; init; }

    /// <summary>The index that the command uses instead of that of the repository; only a repair does, for the one that it prepares.</summary>
    public string? IndexFile { get; init; }

    /// <summary>What the reflog says the command was a part of; <see langword="null"/> for the command itself.</summary>
    public string? ReflogAction { get; init; }

    /// <summary>Data written to standard input; the stream is read to its end, then stdin is closed.</summary>
    public Stream? StandardInput { get; init; }

    /// <summary>
    /// Paths for <c>--pathspec-from-file=- --pathspec-file-nul</c>, written to standard input instead of
    /// <see cref="StandardInput"/>. Their number is not limited by the length of a command line.
    /// </summary>
    public IReadOnlyList<string>? StandardInputPaths { get; init; }

    /// <summary>
    /// Receives every line of standard error while git runs, also the progress lines git ends with a carriage return
    /// (<c>--progress</c>). The result's <see cref="GitResult.StandardError"/> then keeps only the lines ended with a
    /// newline, as a terminal would show them at the end.
    /// </summary>
    public IProgress<string>? StandardErrorProgress { get; init; }

    /// <summary>Exit codes that are not errors. Some commands report "nothing found" with 1 (check-ignore, config --get).</summary>
    public IReadOnlySet<int> SuccessExitCodes { get; init; } = DefaultSuccessExitCodes;

    /// <summary>
    /// Overrides <see cref="GitOptions.DefaultTimeout"/> or, for writes, <see cref="GitOptions.HookTimeout"/>;
    /// <see cref="System.Threading.Timeout.InfiniteTimeSpan"/> for long-lived processes. With
    /// <see cref="StandardErrorProgress"/> it limits the time without progress, and for a write the time in which neither
    /// git nor a program it runs works, not the whole run.
    /// </summary>
    public TimeSpan? Timeout { get; init; }

    public static IReadOnlySet<int> DefaultSuccessExitCodes { get; } = new HashSet<int> { 0 };

    public string Subcommand => Arguments[0];

    /// <summary>The command line as shown to the user in error messages and the log, without the credentials a URL may contain.</summary>
    public override string ToString() => "git " + string.Join(' ', Arguments.Select(argument => Quote(RemoteUrl.WithoutCredentials(argument))));

    private static string Quote(string argument) =>
        argument.Length > 0 && !argument.Any(c => char.IsWhiteSpace(c) || c is '"' or '\'') ? argument : $"\"{argument.Replace("\"", "\\\"", StringComparison.Ordinal)}\"";
}
