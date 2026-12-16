using System.Globalization;
using System.Text.RegularExpressions;

namespace Burl.Core.Git;

/// <summary>Version of the git executable, from <c>git version</c> (for example "git version 2.45.1.windows.1").</summary>
public sealed partial record GitVersion(int Major, int Minor, int Patch) : IComparable<GitVersion>
{
    public static GitVersion Minimum { get; } = new(2, 30, 0);

    public static bool TryParse(string versionOutput, out GitVersion version)
    {
        ArgumentNullException.ThrowIfNull(versionOutput);

        var match = VersionPattern().Match(versionOutput);
        if (!match.Success)
        {
            version = new GitVersion(0, 0, 0);
            return false;
        }

        version = new GitVersion(
            int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture),
            int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture),
            match.Groups[3].Success ? int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture) : 0);
        return true;
    }

    public int CompareTo(GitVersion? other) =>
        other is null ? 1 : (Major, Minor, Patch).CompareTo((other.Major, other.Minor, other.Patch));

    public static bool operator <(GitVersion left, GitVersion right) => left.CompareTo(right) < 0;

    public static bool operator >(GitVersion left, GitVersion right) => left.CompareTo(right) > 0;

    public static bool operator <=(GitVersion left, GitVersion right) => left.CompareTo(right) <= 0;

    public static bool operator >=(GitVersion left, GitVersion right) => left.CompareTo(right) >= 0;

    public override string ToString() => $"{Major}.{Minor}.{Patch}";

    [GeneratedRegex(@"^git version (\d+)\.(\d+)(?:\.(\d+))?", RegexOptions.CultureInvariant)]
    private static partial Regex VersionPattern();
}
