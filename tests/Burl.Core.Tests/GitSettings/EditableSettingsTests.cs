using Burl.Core.Git;
using Burl.Core.GitSettings;
using Burl.Core.Parsing;
using Burl.Core.Tests.Infrastructure;
using Burl.Core.Trust;
using Burl.Testing;

namespace Burl.Core.Tests.GitSettings;

public sealed class EditableSettingsTests
{
    private static IReadOnlyList<EditableSetting> Installed { get; } = EditableSettings.All(InstalledGit.Version, OperatingSystem.IsWindows());

    [Fact]
    public void All_LeavesOutWhatTheVersionDoesNotKnow()
    {
        Names("2.30.0").ShouldNotContain(EditableSettingName.PushAutoSetupRemote);
        Names("2.30.0").ShouldNotContain(EditableSettingName.CoreFsync);
        Names("2.37.0").ShouldContain(EditableSettingName.PushAutoSetupRemote);
        Names("2.36.0").ShouldContain(EditableSettingName.CoreFsync);
        Names("2.45.0").ShouldNotContain(EditableSettingName.CoreLongPaths);
        Names("2.45.0", isWindows: true).ShouldBe(Enum.GetValues<EditableSettingName>());

        static IEnumerable<EditableSettingName> Names(string version, bool isWindows = false) => EditableSettings.All(Version(version), isWindows).Select(setting => setting.Name);
    }

    /// <summary>A value that git does not know would stop it in every repository.</summary>
    [Fact]
    public void All_HasOnlyValuesThatTheInstalledGitTakes()
    {
        using var repository = TestRepository.Create();
        using var remote = TestRepository.Create();
        remote.WriteFile("a.txt", "one\n").Commit("First");
        repository.Git("remote", "add", "origin", remote.Path);
        repository.Git("pull", "--quiet", "origin", "main");
        repository.Git("branch", "topic");
        repository.WriteFile("a.txt", "mine\n").Commit("Mine");
        repository.Git("switch", "--quiet", "topic");
        repository.WriteFile("a.txt", "theirs\n").Commit("Theirs");

        foreach (var setting in Installed.Where(setting => setting.Choices.Count > 0))
        {
            foreach (var value in setting.Choices)
            {
                ComplaintsAbout(repository, setting, value).ShouldBeEmpty();
            }

            ComplaintsAbout(repository, setting, "burl-odd").ShouldNotBeEmpty($"{setting.Key}: the commands do not read it.");
        }
    }

    private static List<string> ComplaintsAbout(TestRepository repository, EditableSetting setting, string value)
    {
        string[] complaints = ["invalid", "malformed", "unknown", "bad ", "unsupported", "must be one of", "not supported", "unable to parse"];
        string[] commands =
        [
            "status", "diff HEAD~1", "log -p -1", "fetch", "pull --dry-run origin main", "push --dry-run origin topic", "merge main", "merge --abort", "rebase HEAD",
            "commit --dry-run", "tag --list", "tag --annotate --message=x --force v1", "tag --delete v1", "add --all",
            "-c gpg.program=burl-none -c gpg.x509.program=burl-none -c gpg.ssh.program=burl-none -c user.signingKey=x tag --sign --message=x v2",
        ];
        return
        [
            .. commands
                .Select(command => (Command: command, Result: GitCli.Run(repository.Path, null, ["-c", $"{setting.Key}={value}", .. command.Split(' ')])))
                .Where(run => complaints.Any(complaint => run.Result.StandardError.Contains(complaint, StringComparison.OrdinalIgnoreCase)))
                .Select(run => $"{setting.Key}={value} {run.Command}: {run.Result.StandardError}"),
        ];
    }

    /// <summary>Otherwise a change in a repository would keep its writes off until the user trusts it.</summary>
    [Fact]
    public void All_AreHarmlessInARepository()
    {
        foreach (var setting in EditableSettings.All(Version("3.0.0"), isWindows: true))
        {
            foreach (var value in setting.Choices.DefaultIfEmpty("Alice Example"))
            {
                RepositoryCommandSettings.DetectForWrites([new ConfigEntry("local", "file:.git/config", setting.ListedKey, value)], Path.GetTempPath(), Path.GetTempPath())
                    .ShouldBeEmpty($"{setting.Key}={value}");
            }
        }
    }

    [Theory]
    [InlineData(EditableSettingName.PullRebase, "yes", "true")]
    [InlineData(EditableSettingName.PullRebase, null, "true")]
    [InlineData(EditableSettingName.PullRebase, "0", "false")]
    [InlineData(EditableSettingName.PullRebase, "m", "merges")]
    [InlineData(EditableSettingName.PullRebase, "interactive", "interactive")]
    [InlineData(EditableSettingName.PullFf, "only", "only")]
    [InlineData(EditableSettingName.DiffAlgorithm, "default", "myers")]
    [InlineData(EditableSettingName.UserName, "yes", "yes")]
    [InlineData(EditableSettingName.UserName, null, "")]
    [InlineData(EditableSettingName.CoreAutoCrlf, "Input", "input")]
    [InlineData(EditableSettingName.CoreFsync, "committed,index", "committed,index")]
    public void Normalize_NamesAValueAsBurlOffersIt(EditableSettingName name, string? value, string expected) =>
        EditableSettings.Normalize(Setting(name), value).ShouldBe(expected);

    [Theory]
    [InlineData(EditableSettingName.UserName, "Alice Example", true)]
    [InlineData(EditableSettingName.UserName, "Řehoř \"Říha\" #1; \\", true)]
    [InlineData(EditableSettingName.UserName, "", false)]
    [InlineData(EditableSettingName.UserName, " Alice", false)]
    [InlineData(EditableSettingName.UserName, "-x", false)]
    [InlineData(EditableSettingName.UserName, "...", false)]
    [InlineData(EditableSettingName.UserName, "Alice <a@example.com>", false)]
    [InlineData(EditableSettingName.UserName, "Alice\nExample", false)]
    [InlineData(EditableSettingName.UserEmail, "alice@example.com", true)]
    [InlineData(EditableSettingName.UserEmail, "alice @example.com", false)]
    [InlineData(EditableSettingName.UserSigningKey, "~/.ssh/id_ed25519.pub", true)]
    [InlineData(EditableSettingName.InitDefaultBranch, "trunk", true)]
    [InlineData(EditableSettingName.InitDefaultBranch, "a..b", false)]
    [InlineData(EditableSettingName.PullFf, "only", true)]
    [InlineData(EditableSettingName.PullFf, "Only", false)]
    [InlineData(EditableSettingName.PullFf, "", false)]
    [InlineData(EditableSettingName.CoreFsync, "none", false)]
    public void EnsureValid_TakesOnlyWhatGitTakes(EditableSettingName name, string value, bool isValid)
    {
        if (isValid)
        {
            Should.NotThrow(() => EditableSettings.EnsureValid(Setting(name), value));
        }
        else
        {
            Should.Throw<ArgumentException>(() => EditableSettings.EnsureValid(Setting(name), value));
        }
    }

    private static EditableSetting Setting(EditableSettingName name) => EditableSettings.All(Version("3.0.0"), isWindows: true).Single(setting => setting.Name == name);

    private static GitVersion Version(string version)
    {
        GitVersion.TryParse($"git version {version}", out var parsed).ShouldBeTrue();
        return parsed;
    }
}
