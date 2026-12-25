using Burl.Core.Git;
using Burl.Testing;

namespace Burl.Core.Tests.Infrastructure;

/// <summary>The git the tests run with.</summary>
internal static class InstalledGit
{
    public static GitVersion Version { get; } =
        GitVersion.TryParse(GitCli.Expect(Path.GetTempPath(), null, "version"), out var version)
            ? version
            : throw new InvalidOperationException("git printed no version.");
}
