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

    [Theory]
    [InlineData("hook.lint.command", "lint")]
    [InlineData("merge.Union.driver", "tool %O %A %B")]
    [InlineData("core.hookspath", "tools/hooks")]
    [InlineData("core.alternaterefscommand", "tools/refs")]
    [InlineData("core.askpass", "tools/ask")]
    [InlineData("core.gitproxy", "tools/proxy")]
    [InlineData("gpg.ssh.defaultkeycommand", "tools/key")]
    [InlineData("gc.recentobjectshook", "tools/recent")]
    [InlineData("sequence.editor", "tools/editor")]
    [InlineData("pull.rebase", "interactive")]
    [InlineData("branch.main.rebase", "interactive")]
    [InlineData("branch.main.remote", "./inner.git")]
    [InlineData("branch.main.pushremote", "elsewhere")]
    [InlineData("remote.pushdefault", "../inner.git")]
    [InlineData("remote.origin.uploadpack", "tools/upload")]
    [InlineData("remote.origin.receivepack", "tools/receive")]
    [InlineData("remote.origin.url", "../upstream.git")]
    [InlineData("remote.origin.pushurl", "file:///srv/git/upstream.git")]
    [InlineData("remote.origin.url", "ext::tools/transport")]
    [InlineData("remote.origin.url", "C:/upstream.git")]
    [InlineData("remote.origin.url", "unknown://example.com/app.git")]
    [InlineData("remote.origin.url", "")]
    [InlineData("submodule.lib.update", "!tools/update")]
    [InlineData("protocol.allow", "always")]
    [InlineData("protocol.ext.allow", "user")]
    [InlineData("http.proxy", "http://proxy.example.com")]
    [InlineData("http.sslverify", "false")]
    [InlineData("url.https://elsewhere.example/.insteadof", "https://example.com/")]
    [InlineData("include.path", "../shared.gitconfig")]
    [InlineData("rebase.instructionformat", "%s%nexec tools/run")]
    [InlineData("hook.pre-commit.enabled", "true")]
    [InlineData("hook.lint.event", "pre-commit")]
    [InlineData("alias.co.command", "!tools/run")]
    [InlineData("submodule.lib.gitdir", "../elsewhere")]
    [InlineData("promisor.acceptfromserver", "all")]
    [InlineData("transfer.connectivitycheck", "incremental")]
    [InlineData("future.setting", "value")]
    public void DetectForWrites_ListsWhatIsNotKnownToBeHarmless(string key, string value)
    {
        using var common = new TemporaryDirectory();

        RepositoryCommandSettings.DetectForWrites([Local(key, value)], common.Path, common.Path)
            .ShouldHaveSingleItem().ShouldBe(new CommandSetting(key, value, "file:.git/config"));
    }

    [Theory]
    [InlineData("protocol.ext.allow", "never")]
    [InlineData("protocol.file.allow", "always")]
    [InlineData("core.fsmonitor", "true")]
    [InlineData("core.repositoryformatversion", "1")]
    [InlineData("extensions.objectformat", "sha256")]
    [InlineData("user.email", "alice@example.com")]
    [InlineData("commit.gpgsign", "true")]
    [InlineData("pull.rebase", "true")]
    [InlineData("pull.rebase", "merges")]
    [InlineData("branch.main.remote", ".")]
    [InlineData("branch.feature/x.y.merge", "refs/heads/main")]
    [InlineData("branch.main.vscode-merge-base", "origin/main")]
    [InlineData("remote.origin.url", "https://example.com/app.git")]
    [InlineData("remote.origin.url", "ssh://git@example.com/app.git")]
    [InlineData("remote.origin.url", "git@example.com:org/app.git")]
    [InlineData("remote.origin.fetch", "+refs/heads/*:refs/remotes/origin/*")]
    [InlineData("remote.origin.gh-resolved", "base")]
    [InlineData("submodule.lib.url", "../lib.git")]
    [InlineData("submodule.lib.update", "rebase")]
    [InlineData("merge.Union.driver", "")]
    [InlineData("merge.tool", "compare")]
    [InlineData("mergetool.compare.cmd", "tools/compare")]
    [InlineData("difftool.compare.cmd", "tools/compare")]
    [InlineData("revert.reference", "true")]
    [InlineData("stash.index", "true")]
    [InlineData("core.lockfilepid", "true")]
    [InlineData("commitgraph.changedpaths", "true")]
    [InlineData("maintenance.loose-objects.batchsize", "1000")]
    [InlineData("remote.origin.negotiationrestrict", "refs/heads/release/*")]
    public void DetectForWrites_IgnoresHarmlessSettings(string key, string value)
    {
        using var common = new TemporaryDirectory();

        RepositoryCommandSettings.DetectForWrites([Local(key, value)], common.Path, common.Path).ShouldBeEmpty();
    }

    [Fact]
    public void DetectForWrites_AcceptsABranchOfAConfiguredRemote()
    {
        using var common = new TemporaryDirectory();

        RepositoryCommandSettings.DetectForWrites(
            [Local("remote.origin.url", "https://example.com/app.git"), Local("branch.main.remote", "origin"), Local("remote.pushdefault", "origin")],
            common.Path,
            common.Path).ShouldBeEmpty();
    }

    [Fact]
    public void DetectForWrites_ListsCommandsOfARebaseInProgress()
    {
        using var git = new TemporaryDirectory();
        var state = Directory.CreateDirectory(Path.Combine(git.Path, "rebase-merge")).FullName;
        File.WriteAllText(
            Path.Combine(state, "git-rebase-todo"),
            "pick 1111111 One\nexec tools/check\nx tools/check --fast\nfixup -C 2222222 Two\nupdate-ref refs/heads/topic\n\n# exec in a comment\n");

        RepositoryCommandSettings.DetectForWrites([], git.Path, git.Path)
            .Select(setting => setting.Value).ShouldBe(["exec tools/check", "x tools/check --fast"]);
    }

    [Fact]
    public void DetectForWrites_ListsSubmoduleRecursionOfAnyScopeWhenThereAreSubmodules()
    {
        using var common = new TemporaryDirectory();
        ConfigEntry[] config = [new("global", "file:/home/alice/.gitconfig", "submodule.recurse", "true")];

        RepositoryCommandSettings.DetectForWrites(config, common.Path, common.Path).ShouldBeEmpty();
        Directory.CreateDirectory(Path.Combine(common.Path, "modules"));

        RepositoryCommandSettings.DetectForWrites(config, common.Path, common.Path).ShouldHaveSingleItem().Key.ShouldBe("submodule.recurse");
    }

    [Fact]
    public void DetectForWrites_ListsTheHooksGitWouldRun()
    {
        using var common = new TemporaryDirectory();
        var hooks = common.Hooks("pre-commit", "commit-msg", "pre-commit.sample", "notes.txt");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(Path.Combine(hooks, "commit-msg"), UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        var settings = RepositoryCommandSettings.DetectForWrites([Local("user.name", "Alice Example")], common.Path, common.Path);

        settings.Select(s => s.Key).ShouldBe(OperatingSystem.IsWindows() ? ["hooks/pre-commit", "hooks/commit-msg"] : ["hooks/pre-commit"]);
        settings[0].Value.ShouldBe(Path.Combine(hooks, "pre-commit"));
    }

    [Fact]
    public void DetectForWrites_IgnoresTheRepositoryHooksWhenTheUsersConfigMovesThem()
    {
        using var common = new TemporaryDirectory();
        common.Hooks("pre-commit");

        RepositoryCommandSettings.DetectForWrites([new ConfigEntry("global", "file:/home/alice/.gitconfig", "core.hookspath", "/home/alice/hooks")], common.Path, common.Path)
            .ShouldBeEmpty();
    }

    [Fact]
    public void DetectForWrites_IgnoresProgramsFromTheUsersOwnConfig()
    {
        using var common = new TemporaryDirectory();

        RepositoryCommandSettings.DetectForWrites([new ConfigEntry("global", "file:/home/alice/.gitconfig", "merge.Union.driver", "tool")], common.Path, common.Path)
            .ShouldBeEmpty();
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("burl-common-").FullName;

        public string Hooks(params string[] names)
        {
            var hooks = System.IO.Path.Combine(Path, "hooks");
            Directory.CreateDirectory(hooks);
            foreach (var name in names)
            {
                var file = System.IO.Path.Combine(hooks, name);
                File.WriteAllText(file, "#!/bin/sh\n");
                if (!OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                }
            }

            return hooks;
        }

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }

    private static ConfigEntry Local(string key, string value) => new("local", "file:.git/config", key, value);
}
