using Burl.Core.Parsing;
using Burl.Core.Repositories;

namespace Burl.Core.Remotes;

/// <summary>What a fetch of a remote may write, by the refspecs of its <c>remote.&lt;name&gt;.fetch</c>.</summary>
/// <param name="Tracking">The refspecs that write only into <c>refs/remotes/</c>, with those that leave refs out.</param>
/// <param name="WritesElsewhere">Others write local branches, tags or other refs.</param>
/// <param name="Overwriting">The first refspec that may replace or delete local branches with commits of their own, or null.</param>
internal sealed record FetchTargets(IReadOnlyList<string> Tracking, bool WritesElsewhere, string? Overwriting)
{
    private const string RemoteBranches = "refs/remotes/";
    private const string LocalBranches = "refs/heads/";

    /// <summary>What git puts <c>refs/</c> before; any other short name is a branch.</summary>
    private static readonly string[] Namespaces = ["heads/", "tags/", "remotes/"];

    public static FetchTargets Of(IReadOnlyList<ConfigEntry> config, string remote)
    {
        var refspecs = config.Where(entry => entry.Key == $"remote.{remote}.fetch").Select(entry => entry.Value).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        var targets = refspecs.ToDictionary(refspec => refspec, TargetOf, StringComparer.Ordinal);
        var prunes = Prunes(config, remote);
        var tracking = refspecs.Where(refspec => targets[refspec]?.StartsWith(RemoteBranches, StringComparison.Ordinal) == true).ToList();
        return new FetchTargets(
            tracking.Count == 0 ? [] : [.. tracking, .. refspecs.Where(refspec => refspec.StartsWith('^'))],
            targets.Values.Any(target => target?.StartsWith(RemoteBranches, StringComparison.Ordinal) == false),
            refspecs.FirstOrDefault(refspec => (refspec.StartsWith('+') || prunes) && IsLocalBranches(targets[refspec])));
    }

    /// <returns>The full name or pattern of what the refspec writes; null when it writes only <c>FETCH_HEAD</c>.</returns>
    private static string? TargetOf(string refspec)
    {
        var separator = refspec.LastIndexOf(':');
        if (separator < 0 || separator == refspec.Length - 1)
        {
            return null;
        }

        var target = refspec[(separator + 1)..];
        return target.StartsWith("refs/", StringComparison.Ordinal) ? target
            : Namespaces.Any(name => target.StartsWith(name, StringComparison.Ordinal)) ? "refs/" + target
            : LocalBranches + target;
    }

    private static bool IsLocalBranches(string? target) =>
        target is not null
        && (target.StartsWith(LocalBranches, StringComparison.Ordinal)
            || (target.IndexOf('*', StringComparison.Ordinal) is >= 0 and var star && LocalBranches.StartsWith(target[..star], StringComparison.Ordinal)));

    private static bool Prunes(IReadOnlyList<ConfigEntry> config, string remote)
    {
        var setting = config.LastOrDefault(entry => entry.Key == $"remote.{remote}.prune") ?? config.LastOrDefault(entry => entry.Key == "fetch.prune");
        return setting is not null && RepositoryConfig.IsTrue(setting.Value);
    }
}
