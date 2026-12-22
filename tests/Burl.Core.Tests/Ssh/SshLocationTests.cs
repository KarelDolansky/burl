using Burl.Core.Ssh;

namespace Burl.Core.Tests.Ssh;

public sealed class SshLocationTests
{
    [Theory]
    [InlineData("ssh://server.test/srv/repo", null, "server.test", null, "/srv/repo")]
    [InlineData("ssh://alice@server.test:2222/srv/repo/", "alice", "server.test", 2222, "/srv/repo")]
    [InlineData("ssh://server.test/~/projects/app", null, "server.test", null, "~/projects/app")]
    [InlineData("ssh://[fe80::1]:22/srv/repo", null, "fe80::1", 22, "/srv/repo")]
    [InlineData("server.test:/srv/repo", null, "server.test", null, "/srv/repo")]
    [InlineData("alice@build-01:projects/app", "alice", "build-01", null, "~/projects/app")]
    [InlineData("homelab:", null, "homelab", null, "~")]
    public void TryParse_ReadsGitsRemoteSyntax(string text, string? user, string host, int? port, string path)
    {
        SshLocation.TryParse(text, out var location).ShouldBeTrue();

        location.ShouldNotBeNull();
        location.Destination.User.ShouldBe(user);
        location.Destination.Host.ShouldBe(host);
        location.Destination.Port.ShouldBe(port);
        location.Path.ShouldBe(path);
        SshLocation.TryParse(location.ToString(), out var again).ShouldBeTrue();
        again.ShouldBe(location);
    }

    [Theory]
    [InlineData(null, "server.test", null, "server.test")]
    [InlineData("alice", "server.test", 2222, "alice@server.test:2222")]
    [InlineData("alice", "fe80::1", null, "alice@[fe80::1]")]
    [InlineData(null, "fe80::1", 22, "[fe80::1]:22")]
    public void Destination_ToString_PutsAnIpv6AddressInBrackets(string? user, string host, int? port, string expected) =>
        new SshDestination(user, host, port).ToString().ShouldBe(expected);

    [Theory]
    [InlineData("/home/alice/repo")]
    [InlineData("relative/repo")]
    [InlineData(@"C:\Users\alice\repo")]
    [InlineData("C:/Users/alice/repo")]
    [InlineData(@"\\server\share\repo")]
    public void TryParse_LeavesLocalPaths(string text)
    {
        SshLocation.LooksRemote(text).ShouldBeFalse();
        SshLocation.TryParse(text, out _).ShouldBeFalse();
    }

    [Theory]
    [InlineData("ssh://-oProxyCommand=evil/srv/repo")]
    [InlineData("-oProxyCommand=evil:/srv/repo")]
    [InlineData("ssh://server.test:70000/srv/repo")]
    [InlineData("ssh://server.test")]
    [InlineData("ssh://al ice@server.test/srv")]
    public void TryParse_RefusesWhatSshWouldReadAsAnOptionOrCannotUse(string text) =>
        Should.Throw<ArgumentException>(() => SshLocation.TryParse(text, out _));

    [Theory]
    [InlineData("plain", "'plain'")]
    [InlineData("it's", "'it'\\''s'")]
    [InlineData("$HOME `x` \"y\"", "'$HOME `x` \"y\"'")]
    public void Quote_KeepsEveryCharacter(string text, string quoted) => PosixShell.Quote(text).ShouldBe(quoted);

    [Theory]
    [InlineData("~", "\"$HOME\"")]
    [InlineData("~/a b", "\"$HOME\"/'a b'")]
    [InlineData("/srv/~x", "'/srv/~x'")]
    public void QuotePath_ExpandsOnlyTheHomeDirectory(string path, string quoted) => PosixShell.QuotePath(path).ShouldBe(quoted);
}
