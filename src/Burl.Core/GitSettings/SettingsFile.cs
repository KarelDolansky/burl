using Burl.Core.Content;
using Burl.Core.Git;
using Burl.Core.Parsing;
using Burl.Core.Repositories;

namespace Burl.Core.GitSettings;

/// <summary>The config file that git writes the settings of one scope to.</summary>
internal sealed class SettingsFile
{
    private const string OriginPrefix = "file:";

    private readonly string _workingDirectory;
    private readonly IGitRunner _runner;
    private readonly Dictionary<string, bool> _origins = new(StringComparer.Ordinal);

    /// <param name="path">The full path as git finds it; links are followed.</param>
    /// <param name="scope">The scope, as git names it.</param>
    /// <param name="workingDirectory">Where git runs.</param>
    /// <param name="runner">Runs git there.</param>
    public SettingsFile(string path, string scope, string workingDirectory, IGitRunner runner)
    {
        Location = RepositoryPath.WithoutLinks(Path.GetFullPath(path));
        Scope = scope;
        _workingDirectory = workingDirectory;
        _runner = runner;
    }

    /// <summary>The file itself, no link.</summary>
    public string Location { get; }

    /// <summary>The scope, as git names it.</summary>
    public string Scope { get; }

    /// <summary>The file as an origin.</summary>
    public string Origin => OriginPrefix + Location;

    /// <summary>Whether git found the setting in this file, and not in one that it includes.</summary>
    public bool Contains(ConfigEntry entry)
    {
        if (entry.Scope != Scope)
        {
            return false;
        }

        if (!_origins.TryGetValue(entry.Origin, out var isThis))
        {
            isThis = PathOf(entry.Origin, _workingDirectory) is { } file && IsAt(RepositoryPath.WithoutLinks(file));
            _origins.Add(entry.Origin, isThis);
        }

        return isThis;
    }

    public bool IsAt(string location) =>
        string.Equals(location, Location, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>Whether a setting holds at the same places as those of this file: also from an included file, or for one worktree.</summary>
    public bool IsInScope(ConfigEntry entry) => entry.Scope == Scope || (Scope == GitScope.Repository && entry.Scope == GitScope.Worktree);

    /// <inheritdoc cref="ReadAllAsync(IGitRunner, string, CancellationToken)"/>
    public Task<IReadOnlyList<ConfigEntry>> ReadAllAsync(CancellationToken cancellationToken) => ReadAllAsync(_runner, _workingDirectory, cancellationToken);

    /// <summary>Everything that git reads where it runs, without what Burl gives it on the command line.</summary>
    public static async Task<IReadOnlyList<ConfigEntry>> ReadAllAsync(IGitRunner runner, string workingDirectory, CancellationToken cancellationToken) =>
        [.. (await RepositoryConfig.ReadAsync(runner, workingDirectory, cancellationToken)).Where(entry => entry.Scope != GitScope.CommandLine)];

    /// <returns><see langword="null"/> when there is no file yet.</returns>
    /// <exception cref="SettingNotChangedException">It is no file that Burl may replace.</exception>
    public byte[]? Read()
    {
        try
        {
            return FileType.Of(Location) switch
            {
                FileKind.Missing => null,
                FileKind.Regular when new FileInfo(Location).IsReadOnly => throw new SettingNotChangedException(
                    $"'{Location}' is read-only, maybe because another program takes care of it. Nothing was changed."),
                FileKind.Regular => File.ReadAllBytes(Location),
                _ => throw new SettingNotChangedException($"'{Location}' is no usual file, so Burl does not write to it. Nothing was changed."),
            };
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new SettingNotChangedException($"'{Location}' cannot be read: {exception.Message} Nothing was changed.", exception);
        }
    }

    /// <summary>The file that an origin names; <see langword="null"/> when it is none.</summary>
    /// <param name="origin">As git writes it: a relative path starts in the folder where git ran.</param>
    /// <param name="workingDirectory">That folder.</param>
    public static string? PathOf(string origin, string workingDirectory) =>
        NameIn(origin) is { } name ? Path.GetFullPath(name, workingDirectory) : null;

    /// <summary>The file that an origin names, as git writes it.</summary>
    public static string? NameIn(string origin) =>
        origin.StartsWith(OriginPrefix, StringComparison.Ordinal) && origin.Length > OriginPrefix.Length ? origin[OriginPrefix.Length..] : null;
}

/// <summary>git's names of the scopes of a setting.</summary>
internal static class GitScope
{
    public const string System = "system";
    public const string User = "global";
    public const string Repository = "local";
    public const string Worktree = "worktree";
    public const string CommandLine = "command";
}
