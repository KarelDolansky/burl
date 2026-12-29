using System.Text;
using Burl.Core.Git;
using Burl.Core.GitSettings;
using Burl.Core.Repositories;
using Burl.Core.Tests.Infrastructure;
using Burl.Core.Writing;
using Burl.Testing;

namespace Burl.Core.Tests.GitSettings;

/// <summary>The settings of one repository.</summary>
[Collection(nameof(RunsAlone))]
public sealed class RepositorySettingsTests : IDisposable
{
    private readonly UserConfig _config = new();
    private readonly TestRepository _repository = TestRepository.Create();

    public void Dispose()
    {
        _repository.Dispose();
        _config.Dispose();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string ConfigFile => Path.Combine(_repository.GitDirectory, "config");

    [Fact]
    public async Task AChangeStaysInTheRepository_AndCanBeUndone()
    {
        _config.Text = "[user]\n\tname = Bob Example\n";
        var before = await File.ReadAllBytesAsync(ConfigFile, Token);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var changed = await _config.Service.ChangeAsync(context, [new(EditableSettingName.UserName, "Alice Example")], Token);

        _repository.Git("config", "--local", "user.name").ShouldBe("Alice Example");
        _config.Text.ShouldBe("[user]\n\tname = Bob Example\n");
        var overview = await _config.Service.ReadAsync(context, Token);
        overview.File.ShouldBe(Path.Combine(".git", "config"));
        var state = overview.Editable.Single(setting => setting.Name == EditableSettingName.UserName);
        state.Current.ShouldBe(new SettingValue("Alice Example", SettingOrigin.Repository, Path.Combine(".git", "config")));
        state.Otherwise.ShouldBe(new SettingValue("Bob Example", SettingOrigin.AllRepositories, Path.Combine("~", ".gitconfig")));
        overview.All.Where(setting => setting.Key == "user.name").Select(setting => (setting.Value, setting.IsOverridden)).ShouldBe([("Bob Example", true), ("Alice Example", false)]);

        await _config.Service.UndoAsync(context, changed.Id!, Token);
        (await File.ReadAllBytesAsync(ConfigFile, Token)).ShouldBe(before);
    }

    [Fact]
    public async Task ARepositoryOnAServerIsOnlyRead()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The stand-in server needs a POSIX git.");
        _repository.WriteFile("a.txt", "one\n").Commit("First");
        _repository.Git("config", "user.name", "Bob Example");
        var before = await File.ReadAllBytesAsync(ConfigFile, Token);
        await using var context = await Infrastructure.Repositories.OpenAsync("ssh://alice@server.test" + _repository.Path);

        var overview = await _config.Service.ReadAsync(context, Token);
        overview.File.ShouldBeNull();
        overview.Editable.Single(setting => setting.Name == EditableSettingName.UserName).ShouldSatisfyAllConditions(
            state => state.Current.Value.ShouldBe("Bob Example"),
            state => state.IsFromFile.ShouldBeFalse());
        await Should.ThrowAsync<RemoteRepositoryReadOnlyException>(() => _config.Service.ChangeAsync(context, [new(EditableSettingName.UserName, "Alice Example")], Token));
        await Should.ThrowAsync<RemoteRepositoryReadOnlyException>(() => _config.Service.UndoAsync(context, "20240115T090000000-01234567", Token));

        (await File.ReadAllBytesAsync(ConfigFile, Token)).ShouldBe(before);
        _config.Kept.ShouldBe(0);
    }

    /// <summary>git reads a file that is new after that of the user.</summary>
    [Fact]
    public async Task ARepositoryWithoutAConfigFileGetsOne()
    {
        _repository.WriteFile("a.txt", "one\n").Commit("First");
        _config.Text = "[user]\n\tname = Bob Example\n[fetch]\n\tprune = true\n";
        File.Delete(ConfigFile);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var changed = await _config.Service.ChangeAsync(context, [new(EditableSettingName.UserName, "Alice Example")], Token);

        _repository.Git("config", "user.name").ShouldBe("Alice Example");
        await _config.Service.UndoAsync(context, changed.Id!, Token);
        File.Exists(ConfigFile).ShouldBeFalse();
    }

    [Fact]
    public async Task AChangeOfOneFileIsNotUndoneInAnother()
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var changed = await _config.Service.ChangeAsync(context, [new(EditableSettingName.UserName, "Alice Example")], Token);
        var file = await File.ReadAllBytesAsync(ConfigFile, Token);
        await File.WriteAllBytesAsync(_config.File, file, Token);

        await Should.ThrowAsync<SettingsUndoException>(() => _config.Service.UndoAsync(changed.Id!, Token));

        (await File.ReadAllBytesAsync(_config.File, Token)).ShouldBe(file);
    }

    [Fact]
    public async Task ASettingForAllRepositoriesOnlyIsNotThere()
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await _config.Service.ReadAsync(context, Token)).Editable.ShouldNotContain(setting => setting.Name == EditableSettingName.InitDefaultBranch);
        await Should.ThrowAsync<ArgumentException>(() => _config.Service.ChangeAsync(context, [new(EditableSettingName.InitDefaultBranch, "trunk")], Token));
    }

    [Fact]
    public async Task ARepositoryThatDefinesProgramsHasToBeTrusted()
    {
        _repository.Git("config", "core.sshCommand", "touch marker");
        var before = await File.ReadAllBytesAsync(ConfigFile, Token);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var service = _config.Create(writer: Writers.Create());

        await Should.ThrowAsync<WritesNotAllowedException>(() => service.ChangeAsync(context, [new(EditableSettingName.UserName, "Alice Example")], Token));

        (await File.ReadAllBytesAsync(ConfigFile, Token)).ShouldBe(before);
        (await service.ReadAsync(context, Token)).All.ShouldContain(setting => setting.Key == "core.sshcommand" && setting.RunsProgram && !setting.IsOverridden);
    }

    [Fact]
    public async Task AWorktreeWritesTheConfigOfTheRepository_UnlessItsOwnOverridesIt()
    {
        _repository.WriteFile("a.txt", "one\n").Commit("First");
        _repository.Git("config", "extensions.worktreeConfig", "true");
        var other = _repository.Path + "-tree";
        _repository.Git("worktree", "add", "--quiet", other);
        try
        {
            GitCli.Expect(other, null, "config", "--worktree", "user.email", "tree@example.com");
            await using var context = await Infrastructure.Repositories.OpenAsync(other);

            await _config.Service.ChangeAsync(context, [new(EditableSettingName.UserName, "Alice Example")], Token);
            _repository.Git("config", "--local", "user.name").ShouldBe("Alice Example");

            var before = await File.ReadAllBytesAsync(ConfigFile, Token);
            var refused = await Should.ThrowAsync<SettingNotChangedException>(() => _config.Service.ChangeAsync(context, [new(EditableSettingName.UserEmail, "alice@example.com")], Token));
            refused.Message.ShouldContain("tree@example.com");
            refused.Message.ShouldContain("config.worktree");
            (await File.ReadAllBytesAsync(ConfigFile, Token)).ShouldBe(before);
            (await _config.Service.ReadAsync(context, Token)).Editable.Single(setting => setting.Name == EditableSettingName.UserEmail)
                .ShouldSatisfyAllConditions(state => state.Current.Value.ShouldBe("tree@example.com"), state => state.Otherwise.ShouldBeNull());
        }
        finally
        {
            TestDirectory.Delete(other);
        }
    }

    [Fact]
    public async Task ABareRepositoryHasSettingsToo()
    {
        var bare = _repository.Path + "-bare.git";
        GitCli.Expect(_repository.Path, null, "clone", "--quiet", "--bare", _repository.Path, bare);
        try
        {
            await using var context = await Infrastructure.Repositories.OpenAsync(bare);

            await _config.Service.ChangeAsync(context, [new(EditableSettingName.FetchPrune, "true")], Token);

            GitCli.Expect(bare, null, "config", "--local", "fetch.prune").ShouldBe("true");
            GitCli.Expect(bare, null, "config", "--local", "core.bare").ShouldBe("true");
        }
        finally
        {
            TestDirectory.Delete(bare);
        }
    }

    [Fact]
    public async Task AFileThatTheConfigOfTheUserIncludesForThisRepositoryIsShown()
    {
        await File.WriteAllTextAsync(Path.Combine(_config.Home, "work"), "[user]\n\temail = bob@work.example.com\n", Token);
        var folder = _repository.Git("rev-parse", "--show-toplevel");
        _config.Text = $"[user]\n\temail = bob@example.com\n[includeIf \"gitdir:{folder}/\"]\n\tpath = work\n";
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var state = (await _config.Service.ReadAsync(context, Token)).Editable.Single(setting => setting.Name == EditableSettingName.UserEmail);

        state.Current.ShouldBe(new SettingValue("bob@work.example.com", SettingOrigin.AllRepositories, Path.Combine("~", "work")));
        state.Otherwise.ShouldBeNull();
        (await _config.Service.ReadAsync(Token)).Editable.Single(setting => setting.Name == EditableSettingName.UserEmail).Current.Value.ShouldBe("bob@example.com");
    }

    /// <summary>Configs of all shapes, one change in each. Plain git tells what is different.</summary>
    [Fact]
    public async Task AnyConfig_ChangesInOneSettingOnly()
    {
        // Not those for Windows: no command of git runs there while core.longpaths has a value that is no boolean.
        var settings = EditableSettings.All(InstalledGit.Version, isWindows: false).Where(setting => setting.Key.Split('.')[0] is "user" or "pull" or "core").ToList();
        var changes = 0;
        var refusals = 0;

        // Every config takes about ten starts of git, and those are slow on Windows.
        var configs = OperatingSystem.IsWindows() ? 40 : 200;
        for (var seed = 1; seed <= configs; seed++)
        {
            var random = new Random(seed);
            foreach (var name in new[] { "first", "second" })
            {
                await File.WriteAllTextAsync(Path.Combine(_config.Home, name), Config(random, settings, includes: []), Token);
            }

            var text = Config(random, settings, ["first", "second"]);
            await File.WriteAllBytesAsync(_config.File, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(text), Token);
            var setting = settings[random.Next(settings.Count)];
            var value = random.Next(4) == 0 ? null : setting.Choices.Count > 0 ? setting.Choices[random.Next(setting.Choices.Count)] : "Alice; \"#1\" \\ Example";
            value = setting.Name == EditableSettingName.UserEmail && value is not null ? "alice@example.com" : value;
            var own = Listed(includes: false);
            var everything = Listed(includes: true);

            try
            {
                var changed = await _config.Service.ChangeAsync([new SettingChange(setting.Name, value)], Token);

                Listed(includes: false).Where(entry => entry.Key != setting.ListedKey).ShouldBe(own.Where(entry => entry.Key != setting.ListedKey), $"seed {seed}");
                Listed(includes: true).Where(entry => entry.Key != setting.ListedKey).ShouldBe(everything.Where(entry => entry.Key != setting.ListedKey), $"seed {seed}");
                Listed(includes: false).Where(entry => entry.Key == setting.ListedKey).Select(entry => entry.Value).ShouldBe(value is null ? [] : [value], $"seed {seed}");
                if (value is not null)
                {
                    _config.Get(setting.Key).ShouldBe(value, $"seed {seed}");
                }

                if (changed.Id is { } id)
                {
                    changes++;
                    await _config.Service.UndoAsync(id, Token);
                }
            }
            catch (SettingNotChangedException refusal)
            {
                refusals++;
                var isTwice = own.Count(entry => entry.Key == setting.ListedKey) > 1;
                var isIncluded = everything.Count(entry => entry.Key == setting.ListedKey) > own.Count(entry => entry.Key == setting.ListedKey);
                (isTwice || isIncluded).ShouldBeTrue($"seed {seed}: {refusal.Message}");
            }

            _config.Text.ShouldBe(text, $"seed {seed}");
        }

        changes.ShouldBeGreaterThan(configs * 2 / 5);
        refusals.ShouldBeGreaterThan(configs / 40);
    }

    private List<(string Key, string? Value)> Listed(bool includes) =>
        [.. GitCli.Expect(_config.Home, null, "config", "--file", _config.File, includes ? "--includes" : "--no-includes", "--list", "-z")
            .Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Select(entry => entry.Split('\n', 2))
            .Select(parts => (parts[0], parts.Length > 1 ? parts[1] : null))];

    private static string Config(Random random, List<EditableSetting> settings, string[] includes)
    {
        var newline = random.Next(3) == 0 ? "\r\n" : "\n";
        var text = new StringBuilder();
        var pending = new Queue<string>(includes);
        for (var section = random.Next(1, 7); section > 0; section--)
        {
            if (random.Next(3) == 0)
            {
                text.Append(random.Next(2) == 0 ? "# [user] name = no" : "; \"").Append(newline);
            }

            if (random.Next(4) == 0 && pending.TryDequeue(out var file))
            {
                text.Append("[include]").Append(newline).Append("\tpath = ").Append(file).Append(newline);
                continue;
            }

            if (random.Next(3) == 0)
            {
                text.Append("[remote \"o]#").Append(random.Next(9)).Append("\\\\\"] url = https://example.com/x.git").Append(newline).Append(random.Next(2) == 0 ? newline : string.Empty);
                continue;
            }

            var name = settings[random.Next(settings.Count)].Key.Split('.')[0];
            text.Append('[').Append(random.Next(4) == 0 ? name.ToUpperInvariant() : name).Append(random.Next(5) == 0 ? "] " : "]" + newline);
            foreach (var setting in settings.Where(setting => setting.Key.StartsWith(name + ".", StringComparison.Ordinal) && random.Next(2) == 0))
            {
                var variable = setting.Key.Split('.')[1];
                text.Append(random.Next(2) == 0 ? "\t" : string.Empty)
                    .Append(random.Next(4) == 0 ? variable.ToLowerInvariant() : variable)
                    .Append(random.Next(6) switch
                    {
                        0 => string.Empty,
                        1 => "=yes",
                        2 => " = \"a # b\"; c",
                        3 => $" = a \\{newline}  b # \"c",
                        4 => " = \"\\\"\\t\\\\\"",
                        _ => " =  Bob  Example  # old",
                    })
                    .Append(newline);
            }

            text.Append(random.Next(3) == 0 ? newline : string.Empty);
        }

        return random.Next(4) == 0 ? text.ToString().TrimEnd('\r', '\n') : text.ToString();
    }
}
