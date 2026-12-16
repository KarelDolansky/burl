using Burl.Core.Parsing;
using Burl.Core.Trust;

namespace Burl.Core.Tests.Trust;

public sealed class RepositoryCommandSettingsTests
{
    [Theory]
    [InlineData("core.fsmonitor", "/tmp/hook.sh")]
    [InlineData("core.sshcommand", "ssh -i key")]
    [InlineData("diff.external", "tool")]
    [InlineData("diff.X.textconv", "tool")]
    [InlineData("diff.X.command", "tool")]
    [InlineData("filter.X.clean", "tool")]
    [InlineData("filter.X.smudge", "tool")]
    [InlineData("filter.X.process", "tool")]
    [InlineData("gpg.program", "tool")]
    [InlineData("gpg.ssh.program", "tool")]
    [InlineData("credential.helper", "store")]
    [InlineData("credential.https://example.com.helper", "store")]
    public void Detect_FindsRepositoryLocalCommands(string key, string value) =>
        RepositoryCommandSettings.Detect([Local(key, value)]).ShouldHaveSingleItem().ShouldBe(new CommandSetting(key, value, "file:.git/config"));

    [Theory]
    [InlineData("core.fsmonitor", "true")]
    [InlineData("core.fsmonitor", "false")]
    [InlineData("core.fsmonitor", "Yes")]
    [InlineData("diff.textconv", "tool")]
    [InlineData("filter.clean", "tool")]
    [InlineData("diff.X.binary", "true")]
    [InlineData("filter.X.required", "true")]
    [InlineData("user.name", "Alice Example")]
    [InlineData("gpg.program", "")]
    public void Detect_IgnoresSettingsThatRunNothing(string key, string value) =>
        RepositoryCommandSettings.Detect([Local(key, value)]).ShouldBeEmpty();

    [Theory]
    [InlineData("global")]
    [InlineData("system")]
    [InlineData("command")]
    public void Detect_TrustsTheUsersOwnConfig(string scope) =>
        RepositoryCommandSettings.Detect([new ConfigEntry(scope, "file:/home/config", "filter.lfs.clean", "git-lfs clean")]).ShouldBeEmpty();

    [Fact]
    public void Detect_IncludesWorktreeConfig() =>
        RepositoryCommandSettings.Detect([new ConfigEntry("worktree", "file:.git/config.worktree", "core.fsmonitor", "hook")]).ShouldHaveSingleItem();

    [Fact]
    public void Neutralise_DisablesEveryDetectedCommand()
    {
        var settings = RepositoryCommandSettings.Detect(
        [
            Local("core.fsmonitor", "hook"),
            Local("filter.Media.clean", "tool"),
            Local("filter.Media.smudge", "tool"),
            Local("diff.X.textconv", "tool"),
            Local("gpg.program", "tool"),
            Local("gpg.ssh.program", "tool"),
            Local("core.sshcommand", "tool"),
            Local("credential.helper", "tool"),
        ]);

        var overrides = RepositoryCommandSettings.Neutralise(settings);

        overrides.ShouldBe(
            [
                new("core.fsmonitor", "false"),
                new("filter.Media.clean", ""),
                new("filter.Media.smudge", ""),
                new("filter.Media.process", ""),
                new("filter.Media.required", "false"),
                new("gpg.program", ""),
                new("gpg.ssh.program", ""),
                new("core.sshcommand", ""),
                new("credential.helper", ""),
            ],
            ignoreOrder: true);
    }

    private static ConfigEntry Local(string key, string value) => new("local", "file:.git/config", key, value);
}
