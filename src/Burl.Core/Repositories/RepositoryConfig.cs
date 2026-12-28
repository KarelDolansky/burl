using Burl.Core.Git;
using Burl.Core.Parsing;
using Burl.Core.Trust;

namespace Burl.Core.Repositories;

/// <summary>The effective config of a repository, read once when it is opened.</summary>
public static class RepositoryConfig
{
    /// <summary>All scopes with their origins. Reading config runs nothing the repository defines.</summary>
    public static async Task<IReadOnlyList<ConfigEntry>> ReadAsync(IGitRunner runner, string repositoryPath, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(runner);
        var result = await runner.RunAsync(
            new GitRequest(repositoryPath, "config", "--list", "--show-scope", "--show-origin", "-z"),
            cancellationToken);
        return ConfigListParser.Parse(result.StandardOutput.Span);
    }

    /// <summary>
    /// A partial clone: objects may be missing locally and reading one would download it from a promisor remote
    /// (<c>extensions.partialClone</c> or any <c>remote.&lt;name&gt;.promisor</c> set to true).
    /// </summary>
    public static bool IsPartialClone(IReadOnlyList<ConfigEntry> config)
    {
        ArgumentNullException.ThrowIfNull(config);

        // The last definition of a key wins, as in git.
        var effective = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var entry in config)
        {
            effective[entry.Key] = entry.Value;
        }

        return effective.Any(setting =>
            (string.Equals(setting.Key, "extensions.partialclone", StringComparison.Ordinal) && !string.IsNullOrEmpty(setting.Value))
            || (setting.Key.StartsWith("remote.", StringComparison.Ordinal)
                && setting.Key.EndsWith(".promisor", StringComparison.Ordinal)
                && IsTrue(setting.Value)));
    }

    /// <summary>Whether git notes where HEAD and the branches were (<c>core.logAllRefUpdates</c>); a bare repository does it only when asked to.</summary>
    public static bool KeepsReflog(IReadOnlyList<ConfigEntry> config, bool isBare)
    {
        ArgumentNullException.ThrowIfNull(config);
        return config.LastOrDefault(entry => entry.Key == "core.logallrefupdates") is { } setting
            ? IsTrue(setting.Value) || string.Equals(setting.Value, "always", StringComparison.OrdinalIgnoreCase)
            : !isBare;
    }

    /// <summary>The remotes that a partial clone downloads missing objects from, in the order git asks them.</summary>
    public static IReadOnlyList<string> PromisorRemotes(IReadOnlyList<ConfigEntry> config)
    {
        ArgumentNullException.ThrowIfNull(config);
        var remotes = new List<string>();
        string? last = null;
        foreach (var entry in config)
        {
            switch (ConfigKey.Split(entry.Key))
            {
                case ("remote", { } remote, "promisor"):
                    remotes.Remove(remote);
                    if (IsTrue(entry.Value))
                    {
                        remotes.Add(remote);
                    }

                    break;
                case ("extensions", null, "partialclone"):
                    last = entry.Value;
                    break;
            }
        }

        if (!string.IsNullOrEmpty(last))
        {
            remotes.Remove(last);
            remotes.Add(last);
        }

        return remotes;
    }

    /// <summary>
    /// Whether a filter is defined that can change what git compares of a working-tree file. Git LFS is left out: it is
    /// installed for all repositories of many users, and its pointers are recognised without its settings.
    /// </summary>
    public static bool HasFilters(IReadOnlyList<ConfigEntry> config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return config.Any(entry =>
            entry.Key.StartsWith("filter.", StringComparison.Ordinal)
            && !entry.Key.StartsWith("filter.lfs.", StringComparison.Ordinal)
            && (entry.Key.EndsWith(".clean", StringComparison.Ordinal) || entry.Key.EndsWith(".process", StringComparison.Ordinal)));
    }

    /// <summary>
    /// Where Git LFS keeps its objects (<c>lfs.storage</c>), relative to the common git directory unless absolute. A path the
    /// repository sets itself counts only once the repository is trusted: a Windows path can name another computer
    /// (<c>\\server\share</c>), and reading there logs the user in to it.
    /// </summary>
    public static string LfsStorage(IReadOnlyList<ConfigEntry> config, bool isTrusted)
    {
        ArgumentNullException.ThrowIfNull(config);
        return config.LastOrDefault(entry =>
            entry.Key == "lfs.storage" && !string.IsNullOrEmpty(entry.Value) && (isTrusted || !entry.IsRepositoryLocal))?.Value ?? "lfs";
    }

    /// <summary>Whether a setting is there and true. The last entry holds.</summary>
    /// <param name="entries">All settings, as git lists them.</param>
    /// <param name="key">The key in lower case.</param>
    public static bool IsSet(IReadOnlyList<ConfigEntry> entries, string key) =>
        Find(entries, key) == true;

    /// <summary>What a boolean setting says. The last entry holds.</summary>
    /// <param name="entries">All settings, as git lists them.</param>
    /// <param name="key">The key in lower case.</param>
    /// <returns><see langword="null"/> when it is not set or no boolean.</returns>
    public static bool? Find(IReadOnlyList<ConfigEntry> entries, string key) =>
        entries.LastOrDefault(entry => entry.Key == key) is { } setting ? Boolean(setting.Value) : null;

    /// <summary>git's boolean syntax: a key without a value, <c>true</c>, <c>yes</c>, <c>on</c> or a non-zero number.</summary>
    public static bool IsTrue(string? value) => Boolean(value) == true;

    /// <summary>A boolean in git's syntax; an empty value, <c>false</c>, <c>no</c>, <c>off</c> and zero are false.</summary>
    /// <returns><see langword="null"/> when it is none.</returns>
    public static bool? Boolean(string? value) => value?.ToLowerInvariant() switch
    {
        null or "true" or "yes" or "on" => true,
        "" or "false" or "no" or "off" => false,
        _ => long.TryParse(value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var number) ? number != 0 : null,
    };
}
