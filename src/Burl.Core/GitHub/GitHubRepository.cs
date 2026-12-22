using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Burl.Core.Remotes;

namespace Burl.Core.GitHub;

/// <summary>A repository on github.com that a remote of the local repository points to.</summary>
/// <param name="Remote">The name of the remote.</param>
/// <param name="Owner">The user or organization that owns the repository.</param>
/// <param name="Name">The repository's name, without <c>.git</c>.</param>
public sealed partial record GitHubRepository(string Remote, string Owner, string Name)
{
    public const string Host = "github.com";

    private static readonly string[] Hosts = [Host, "ssh." + Host, "www." + Host];

    private static readonly string[] Schemes = ["https", "http", "ssh", "git", "git+ssh"];

    /// <summary>The repository's page.</summary>
    public Uri WebUrl => new($"https://{Host}/{Owner}/{Name}");

    /// <summary>The GitHub repository of <c>origin</c>, else of the first remote on github.com; null when none is.</summary>
    public static GitHubRepository? Of(IReadOnlyList<RemoteInfo> remotes)
    {
        ArgumentNullException.ThrowIfNull(remotes);
        GitHubRepository? first = null;
        foreach (var remote in remotes)
        {
            if (!TryParse(remote.Url, out var owner, out var name))
            {
                continue;
            }

            var repository = new GitHubRepository(remote.Name, owner, name);
            if (remote.Name == "origin")
            {
                return repository;
            }

            first ??= repository;
        }

        return first;
    }

    /// <summary>
    /// Reads the owner and name from a remote URL on github.com: <c>https://github.com/owner/name.git</c>,
    /// <c>git@github.com:owner/name.git</c>, <c>ssh://git@github.com/owner/name</c> and the <c>ssh.github.com</c> host.
    /// </summary>
    public static bool TryParse(string url, [NotNullWhen(true)] out string? owner, [NotNullWhen(true)] out string? name)
    {
        ArgumentNullException.ThrowIfNull(url);
        owner = null;
        name = null;
        string path;
        if (ScpPattern().Match(url) is { Success: true } scp)
        {
            if (!IsGitHubHost(scp.Groups["host"].Value))
            {
                return false;
            }

            path = scp.Groups["path"].Value;
        }
        else if (Uri.TryCreate(url, UriKind.Absolute, out var uri)
            && Schemes.Contains(uri.Scheme, StringComparer.OrdinalIgnoreCase)
            && IsGitHubHost(uri.Host))
        {
            path = uri.AbsolutePath;
        }
        else
        {
            return false;
        }

        var segments = path.Trim('/').Split('/');
        if (segments.Length != 2)
        {
            return false;
        }

        var repository = segments[1].EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? segments[1][..^4] : segments[1];
        if (!OwnerPattern().IsMatch(segments[0]) || !NamePattern().IsMatch(repository) || repository is "." or "..")
        {
            return false;
        }

        owner = segments[0];
        name = repository;
        return true;
    }

    private static bool IsGitHubHost(string host) => Hosts.Contains(host, StringComparer.OrdinalIgnoreCase);

    [GeneratedRegex(@"^(?:[^@/:]+@)?(?<host>[^@/:]+):(?<path>[^/].*)$")]
    private static partial Regex ScpPattern();

    [GeneratedRegex("^[A-Za-z0-9](?:[A-Za-z0-9-]{0,38})$")]
    private static partial Regex OwnerPattern();

    [GeneratedRegex("^[A-Za-z0-9._-]{1,100}$")]
    private static partial Regex NamePattern();
}
