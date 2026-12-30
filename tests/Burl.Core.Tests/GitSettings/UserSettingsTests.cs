using System.Text;
using Burl.Core.Git;
using Burl.Core.GitSettings;
using Burl.Core.Remotes;
using Burl.Core.Tests.Infrastructure;
using Burl.Core.Writing;
using Burl.Testing;
using Microsoft.Extensions.Time.Testing;
using Xunit.Sdk;

namespace Burl.Core.Tests.GitSettings;

/// <summary>The settings for all repositories, in a home directory of the test.</summary>
[Collection(nameof(RunsAlone))]
public sealed class UserSettingsTests : IDisposable
{
    private readonly UserConfig _config = new();

    public void Dispose() => _config.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private Task<SettingsChanged> SetAsync(EditableSettingName name, string? value) => _config.Service.ChangeAsync([new SettingChange(name, value)], Token);

    private async Task<EditableSettingState> StateOfAsync(EditableSettingName name) =>
        (await _config.Service.ReadAsync(Token)).Editable.Single(setting => setting.Name == name);

    [Fact]
    public async Task AFirstSettingMakesTheFile_AndAnUndoRemovesIt()
    {
        var changed = await SetAsync(EditableSettingName.UserName, "Alice Example");

        _config.Text.ShouldBe("[user]\n\tname = Alice Example\n");
        changed.LostComments.ShouldBeEmpty();

        await _config.Service.UndoAsync(changed.Id!, Token);

        File.Exists(_config.File).ShouldBeFalse();
        Directory.EnumerateFileSystemEntries(_config.Home).ShouldBeEmpty();
    }

    public static TheoryData<string, string> Files => new()
    {
        { "# mine\n[user]\n\tname = Bob Example # at work\n\temail = \"bob@example.com\" ; old\n\n[alias]\n\tlg = \"log --format='%h; %s' # all\"\n", "[user]\n\tname = Alice Example\n" },
        { "[user]\r\n\temail = bob@example.com\r\n\tname = Bob Example\r\n[core]\r\n\teditor = \"'C:/Program Files/Editor/editor.exe' --wait\"\r\n", "\tname = Alice Example\n" },
        { "\uFEFF[user]\n\tname = Bob Example\n", "\tname = Alice Example\n" },
        { "[user] name = Bob Example\n", "\tname = Alice Example\n" },
        { "[USER]\n  Name=Bob \\\n  Example\n[color]\n\tui = auto", "\tname = Alice Example\n" },
        { "[remote \"a \\\"b\\\" # c\"]\n\turl = https://example.com/x.git\n[user]\n\tname = \"Bob; Example\"", "\tname = Alice Example\n" },
        { "[core]\n\teditor = vim\n[user]\n[pull]\n\tff = only\n", "[user]\n\tname = Alice Example\n" },
        { "[core]\n\tpager\n\n\n", "[user]\n\tname = Alice Example\n" },
    };

    [Theory]
    [MemberData(nameof(Files))]
    public async Task AChangeLeavesEverythingElseAsItIs(string before, string line)
    {
        _config.Text = before;
        var others = Listed().Where(entry => !entry.StartsWith("user.name", StringComparison.Ordinal)).ToList();

        var changed = await SetAsync(EditableSettingName.UserName, "Alice Example");

        _config.Text.ShouldContain(line);
        _config.Get("user.name").ShouldBe("Alice Example");
        Listed().Where(entry => !entry.StartsWith("user.name", StringComparison.Ordinal)).ShouldBe(others);
        foreach (var untouched in before.Split('\n').Where(text => !text.Contains("ame", StringComparison.OrdinalIgnoreCase) && !text.Contains("Example", StringComparison.Ordinal)))
        {
            _config.Text.Split('\n').ShouldContain(untouched);
        }

        await _config.Service.UndoAsync(changed.Id!, Token);
        _config.Text.ShouldBe(before);
    }

    [Fact]
    public async Task ItSaysWhichCommentsWereLost()
    {
        _config.Text = "[user]\n\t# full name\n\tname = Bob Example # at work\n\temail = bob@example.com ; old\n";

        (await SetAsync(EditableSettingName.UserName, "Alice Example")).LostComments.ShouldBe(["# at work"]);
        _config.Text.ShouldBe("[user]\n\t# full name\n\tname = Alice Example\n\temail = bob@example.com ; old\n");
        (await SetAsync(EditableSettingName.UserEmail, null)).LostComments.ShouldBe(["; old"]);
    }

    [Fact]
    public async Task ASettingIsTakenOut()
    {
        _config.Text = "[pull]\n\trebase = true\n[user]\n\tname = Bob Example\n";

        var changed = await SetAsync(EditableSettingName.PullRebase, null);

        _config.Text.ShouldBe("[user]\n\tname = Bob Example\n");
        await _config.Service.UndoAsync(changed.Id!, Token);
        _config.Get("pull.rebase").ShouldBe("true");
    }

    [Fact]
    public async Task WhatIsSoAlreadyWritesNothing()
    {
        _config.Text = "[user]\n\tname = \"Bob Example\" # mine\n";
        var written = new DateTime(2024, 1, 15, 9, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(_config.File, written);

        (await SetAsync(EditableSettingName.UserName, "Bob Example")).Id.ShouldBeNull();
        (await SetAsync(EditableSettingName.UserEmail, null)).Id.ShouldBeNull();

        File.GetLastWriteTimeUtc(_config.File).ShouldBe(written);
        _config.Kept.ShouldBe(0);
    }

    [Fact]
    public async Task SeveralSettingsAreOneChange()
    {
        _config.Text = "[core]\n\teditor = vim\n";

        var changed = await _config.Service.ChangeAsync([new(EditableSettingName.UserName, "Alice Example"), new(EditableSettingName.UserEmail, "alice@example.com")], Token);

        _config.Text.ShouldBe("[core]\n\teditor = vim\n[user]\n\tname = Alice Example\n\temail = alice@example.com\n");
        await _config.Service.UndoAsync(changed.Id!, Token);
        _config.Text.ShouldBe("[core]\n\teditor = vim\n");
    }

    [Fact]
    public async Task OneThatIsRefusedStopsAll()
    {
        const string Before = "[user]\n\temail = a@example.com\n\temail = b@example.com\n";
        _config.Text = Before;

        var refused = await Should.ThrowAsync<SettingNotChangedException>(() =>
            _config.Service.ChangeAsync([new(EditableSettingName.UserName, "Alice Example"), new(EditableSettingName.UserEmail, "alice@example.com")], Token));

        refused.Message.ShouldContain("more than once");
        _config.Text.ShouldBe(Before);
        _config.Kept.ShouldBe(0);
    }

    [Fact]
    public async Task TheFileInTheConfigDirectoryIsUsedWhenItIsTheOnlyOne()
    {
        var shared = Path.Combine(_config.Home, ".config", "git", "config");
        Directory.CreateDirectory(Path.GetDirectoryName(shared)!);
        await File.WriteAllTextAsync(shared, "[user]\n\tname = Bob Example\n", Token);

        await SetAsync(EditableSettingName.UserName, "Alice Example");

        (await File.ReadAllTextAsync(shared, Token)).ShouldBe("[user]\n\tname = Alice Example\n");
        File.Exists(_config.File).ShouldBeFalse();
        (await _config.Service.ReadAsync(Token)).File.ShouldBe(Path.Combine("~", ".config", "git", "config"));

        _config.Text = "[core]\n\teditor = vim\n";
        (await StateOfAsync(EditableSettingName.UserName)).ShouldSatisfyAllConditions(
            state => state.Current.ShouldBe(new SettingValue("Alice Example", SettingOrigin.AllRepositories, Path.Combine("~", ".config", "git", "config"))),
            state => state.Otherwise.ShouldBeNull(),
            state => state.IsFromFile.ShouldBeFalse());

        await SetAsync(EditableSettingName.UserName, "Carol Example");

        _config.Get("user.name").ShouldBe("Carol Example");
        (await File.ReadAllTextAsync(shared, Token)).ShouldBe("[user]\n\tname = Alice Example\n");
        (await StateOfAsync(EditableSettingName.UserName)).Otherwise!.Value.ShouldBe("Alice Example");
    }

    [Fact]
    public async Task ALinkStaysALink()
    {
        if (OperatingSystem.IsWindows())
        {
            throw SkipException.ForSkip("Windows lets only some users create links.");
        }

        var target = Path.Combine(_config.Home, "dotfiles", "gitconfig");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        await File.WriteAllTextAsync(target, "[user]\n\tname = Bob Example\n", Token);
        File.SetUnixFileMode(target, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.CreateSymbolicLink(_config.File, Path.Combine("dotfiles", "gitconfig"));

        var changed = await SetAsync(EditableSettingName.UserName, "Alice Example");

        new FileInfo(_config.File).LinkTarget.ShouldBe(Path.Combine("dotfiles", "gitconfig"));
        (await StateOfAsync(EditableSettingName.UserName)).IsFromFile.ShouldBeTrue();
        (await File.ReadAllTextAsync(target, Token)).ShouldBe("[user]\n\tname = Alice Example\n");
        File.GetUnixFileMode(target).ShouldBe(UnixFileMode.UserRead | UnixFileMode.UserWrite);
        await _config.Service.UndoAsync(changed.Id!, Token);
        (await File.ReadAllTextAsync(target, Token)).ShouldBe("[user]\n\tname = Bob Example\n");
    }

    [Theory]
    [InlineData("[include]\n\tpath = more\n[user]\n\tname = Bob Example\n", true)]
    [InlineData("[user]\n\tname = Bob Example\n[include]\n\tpath = more\n", false)]
    [InlineData("[include]\n\tpath = more\n", true)]
    [InlineData("[user]\n\temail = bob@example.com\n[include]\n\tpath = more\n", false)]
    [InlineData("[user]\n\temail = bob@example.com\n[include]\n\tpath = more\n[user]\n\tuseConfigOnly = true\n", true)]
    [InlineData("[include]\n\tpath = more\n[include]\n\tpath = other\n", true)]
    [InlineData("[user]\n\temail = bob@example.com\n[include]\n\tpath = other\n[include]\n\tpath = more\n[core]\n\teditor = vim\n", false)]
    public async Task ASettingThatAnIncludedFileOverridesIsRefused(string text, bool hasEffect)
    {
        await File.WriteAllTextAsync(Path.Combine(_config.Home, "more"), "[user]\n\tname = Included Example\n[core]\n\tpager = less\n", Token);
        await File.WriteAllTextAsync(Path.Combine(_config.Home, "other"), "[include]\n\tpath = more\n[log]\n\tdate = iso\n", Token);
        _config.Text = text;

        if (hasEffect)
        {
            await SetAsync(EditableSettingName.UserName, "Alice Example");
            _config.Get("user.name").ShouldBe("Alice Example");
            return;
        }

        var refused = await Should.ThrowAsync<SettingNotChangedException>(() => SetAsync(EditableSettingName.UserName, "Alice Example"));
        refused.Message.ShouldContain("Included Example");
        refused.Message.ShouldContain("more'");
        _config.Text.ShouldBe(text);
        _config.Kept.ShouldBe(0);
    }

    [Fact]
    public async Task AValueThatIsThereAlreadyButHasNoEffectIsRefusedToo()
    {
        await File.WriteAllTextAsync(Path.Combine(_config.Home, "more"), "[user]\n\tname = Included Example\n", Token);
        const string Before = "[user]\n\tname = Alice Example\n[include]\n\tpath = more\n";
        _config.Text = Before;

        (await StateOfAsync(EditableSettingName.UserName)).ShouldSatisfyAllConditions(
            state => state.IsFromFile.ShouldBeFalse(),
            state => state.Otherwise!.Value.ShouldBe("Included Example"));
        (await Should.ThrowAsync<SettingNotChangedException>(() => SetAsync(EditableSettingName.UserName, "Alice Example"))).Message.ShouldContain("Included Example");

        _config.Text.ShouldBe(Before);
        _config.Kept.ShouldBe(0);
        await SetAsync(EditableSettingName.UserName, null);
        _config.Text.ShouldNotContain("Alice Example");
    }

    [Fact]
    public async Task ADamagedFileIsLeftAlone()
    {
        const string Damaged = "[user]\n\tname = Bob Example\n[core\n";
        _config.Text = Damaged;

        (await Should.ThrowAsync<GitCommandFailedException>(() => SetAsync(EditableSettingName.UserName, "Alice Example"))).StandardError.ShouldContain("bad config line 3");

        _config.Text.ShouldBe(Damaged);
        _config.Kept.ShouldBe(0);
    }

    [Fact]
    public async Task AReadOnlyFileIsLeftAlone()
    {
        _config.Text = "[user]\n\tname = Bob Example\n";
        new FileInfo(_config.File).IsReadOnly = true;

        (await Should.ThrowAsync<SettingNotChangedException>(() => SetAsync(EditableSettingName.UserName, "Alice Example"))).Message.ShouldContain("read-only");

        _config.Text.ShouldBe("[user]\n\tname = Bob Example\n");
    }

    [Fact]
    public async Task ADirectoryWhereNothingCanBeWrittenIsNoReasonToFail()
    {
        if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess)
        {
            throw SkipException.ForSkip("Uses the permissions of a folder.");
        }

        _config.Text = "[user]\n\tname = Bob Example\n";
        var mode = File.GetUnixFileMode(_config.Home);
        File.SetUnixFileMode(_config.Home, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            (await Should.ThrowAsync<SettingNotChangedException>(() => SetAsync(EditableSettingName.UserName, "Alice Example"))).Message.ShouldContain("cannot be written");
        }
        finally
        {
            File.SetUnixFileMode(_config.Home, mode);
        }

        _config.Text.ShouldBe("[user]\n\tname = Bob Example\n");
        _config.Kept.ShouldBe(0);
    }

    [Fact]
    public async Task ADeviceIsNoFileToReplace()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows() || InstalledGit.Version < new GitVersion(2, 32, 0), "There is no /dev/null, or git has no GIT_CONFIG_GLOBAL.");
        Environment.SetEnvironmentVariable("GIT_CONFIG_GLOBAL", "/dev/null");

        (await Should.ThrowAsync<SettingNotChangedException>(() => SetAsync(EditableSettingName.UserName, "Alice Example"))).Message.ShouldContain("no usual file");
    }

    [Fact]
    public async Task ItWaitsForNoOtherProgramThatHoldsTheFile()
    {
        _config.Text = "[user]\n\tname = Bob Example\n";
        await File.WriteAllTextAsync(_config.File + ".lock", string.Empty, Token);

        (await Should.ThrowAsync<SettingNotChangedException>(() => SetAsync(EditableSettingName.UserName, "Alice Example"))).Message.ShouldContain(".gitconfig.lock");

        _config.Text.ShouldBe("[user]\n\tname = Bob Example\n");
        File.Exists(_config.File + ".lock").ShouldBeTrue();
        _config.Kept.ShouldBe(0);
    }

    /// <summary>Another program changes the file after each command that Burl starts, one of them in each run.</summary>
    [Fact]
    public async Task AChangeOfAnotherProgramIsNeverLost()
    {
        const string Before = "[user]\n\tname = Bob Example\n";
        const string Theirs = "[user]\n\tname = Bob Example\n[core]\n\teditor = nano\n";
        _config.Text = Before;
        var commands = 0;
        using (var counting = new ObservedGitRunner(Runners.Create()) { Meanwhile = _ => commands++ })
        {
            await _config.Create(counting).ChangeAsync([new(EditableSettingName.UserName, "Alice Example")], Token);
        }

        commands.ShouldBeGreaterThan(4);
        for (var at = 1; at <= commands; at++)
        {
            _config.Text = Before;
            var count = 0;
            using var disturbing = new ObservedGitRunner(Runners.Create()) { Meanwhile = _ => { if (++count == at) { _config.Text = Theirs; } } };
            try
            {
                await _config.Create(disturbing).ChangeAsync([new(EditableSettingName.UserName, "Alice Example")], Token);
            }
            catch (SettingNotChangedException)
            {
                _config.Get("user.name").ShouldBe("Bob Example", $"after command {at}");
            }

            _config.Get("core.editor").ShouldBe("nano", $"after command {at}");
        }
    }

    [Fact]
    public async Task WhenGitReadsSomethingElseAfterwards_TheEarlierFileComesBack()
    {
        var included = Path.Combine(_config.Home, "more");
        await File.WriteAllTextAsync(included, "[core]\n\teditor = vim\n", Token);
        const string Before = "[include]\n\tpath = more\n[user]\n\tname = Bob Example # mine\n";
        _config.Text = Before;
        using var runner = new ObservedGitRunner(Runners.Create())
        {
            Meanwhile = request =>
            {
                if (request.Writes)
                {
                    File.WriteAllText(included, "[core]\n\teditor = nano\n");
                }
            },
        };

        var refused = await Should.ThrowAsync<SettingNotChangedException>(() => _config.Create(runner).ChangeAsync([new(EditableSettingName.UserName, "Alice Example")], Token));

        refused.Message.ShouldContain("as it was before");
        _config.Text.ShouldBe(Before);
        _config.Kept.ShouldBe(0);
    }

    /// <summary>git writes a new section in front of a byte order mark that is alone in the file, and cannot read it any more.</summary>
    [Fact]
    public async Task AFileThatGitWouldBreakIsLeftAlone()
    {
        _config.Text = "\uFEFF";

        (await Should.ThrowAsync<SettingNotChangedException>(() => SetAsync(EditableSettingName.UserName, "Alice Example"))).Message.ShouldContain("bad config line 3 in the copy. Nothing was changed.");

        _config.Text.ShouldBe("\uFEFF");
        _config.Kept.ShouldBe(0);
    }

    [Fact]
    public async Task WhenGitChangesMoreInTheCopy_TheFileIsNotTouched()
    {
        _config.Text = Bob;
        var written = File.GetLastWriteTimeUtc(_config.File);
        using var runner = new ObservedGitRunner(Runners.Create())
        {
            Meanwhile = request =>
            {
                if (request.Writes)
                {
                    File.AppendAllText(Directory.EnumerateFiles(_config.State, "burl-settings-*", SearchOption.AllDirectories).Single(), "[core]\n\teditor = nano\n");
                }
            },
        };

        (await Should.ThrowAsync<SettingNotChangedException>(() => _config.Create(runner).ChangeAsync([new(EditableSettingName.UserName, "Alice Example")], Token))).Message.ShouldContain("differently too");

        _config.Text.ShouldBe(Bob);
        File.GetLastWriteTimeUtc(_config.File).ShouldBe(written);
        _config.Kept.ShouldBe(0);
    }

    private const string Bob = "[user]\n\tname = Bob Example\n";

    /// <summary>A git that cannot be started any more once the new file is there.</summary>
    private FailingGitRunner GitThatIsGoneAfterwards(Action? meanwhile = null) => new(Runners.Create(), _ =>
    {
        if (!File.Exists(_config.File) || !_config.Text.Contains("Alice", StringComparison.Ordinal))
        {
            return null;
        }

        meanwhile?.Invoke();
        return new GitUnavailableException("git was uninstalled.");
    });

    [Theory]
    [InlineData(Bob)]
    [InlineData(null)]
    public async Task WhenNothingCanBeReadAfterwards_TheEarlierFileComesBack(string? before)
    {
        if (before is not null)
        {
            _config.Text = before;
        }

        var refused = await Should.ThrowAsync<SettingNotChangedException>(() => _config.Create(GitThatIsGoneAfterwards()).ChangeAsync([new(EditableSettingName.UserName, "Alice Example")], Token));

        refused.Message.ShouldContain("git was uninstalled");
        refused.Message.ShouldContain("as it was before");
        (File.Exists(_config.File) ? _config.Text : null).ShouldBe(before);
        _config.Kept.ShouldBe(0);
    }

    [Fact]
    public async Task WhenTheEarlierFileCannotComeBack_ItsCopyIsKept()
    {
        const string Theirs = "[user]\n\tname = Carol Example\n";
        _config.Text = Bob;
        var git = GitThatIsGoneAfterwards(() => _config.Text = Theirs);

        (await Should.ThrowAsync<SettingNotChangedException>(() => _config.Create(git).ChangeAsync([new(EditableSettingName.UserName, "Alice Example")], Token))).Message.ShouldContain("Another program");

        _config.Text.ShouldBe(Theirs);
        (await File.ReadAllTextAsync(Path.Combine(Directory.EnumerateDirectories(_config.State).ShouldHaveSingleItem(), "config"), Token)).ShouldBe(Bob);
    }

    /// <summary>The new value is in the file then, and the user has to know where the earlier file is.</summary>
    [Theory]
    [InlineData(Bob)]
    [InlineData(null)]
    public async Task WhenTheEarlierFileCannotBeWritten_TheErrorSaysWhereItIs(string? before)
    {
        if (before is not null)
        {
            _config.Text = before;
        }

        var git = GitThatIsGoneAfterwards(() => File.WriteAllText(_config.File + ".lock", string.Empty));

        var failure = await Should.ThrowAsync<SettingsNotPutBackException>(() => _config.Create(git).ChangeAsync([new(EditableSettingName.UserName, "Alice Example")], Token));

        _config.Text.ShouldContain("Alice Example");
        failure.Message.ShouldContain("git was uninstalled");
        failure.Message.ShouldNotContain("Nothing was changed");
        var directory = Directory.EnumerateDirectories(_config.State).ShouldHaveSingleItem();
        if (before is null)
        {
            failure.Message.ShouldContain("There was no such file before the change.");
        }
        else
        {
            failure.Message.ShouldContain($"The earlier file is in '{Path.Combine(directory, "config")}'.");
            (await File.ReadAllTextAsync(Path.Combine(directory, "config"), Token)).ShouldBe(before);
        }
    }

    [Fact]
    public async Task AStartedChangeFinishesWhenItsCallerCancels()
    {
        _config.Text = Bob;
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(Token);
        using var runner = new ObservedGitRunner(Runners.Create())
        {
            Meanwhile = request =>
            {
                if (request.Writes)
                {
                    caller.Cancel();
                }
            },
        };

        var changed = await _config.Create(runner).ChangeAsync([new(EditableSettingName.UserName, "Alice Example")], caller.Token);

        caller.IsCancellationRequested.ShouldBeTrue();
        _config.Get("user.name").ShouldBe("Alice Example");
        File.Exists(_config.File + ".lock").ShouldBeFalse();
        await _config.Service.UndoAsync(changed.Id!, Token);
        _config.Text.ShouldBe(Bob);
    }

    /// <summary>A pull puts local changes aside, and the line endings of texts stay, also on Windows.</summary>
    private const string KeepsLineEndings =
        "[user]\n\tname = Alice Example\n\temail = alice@example.com\n[pull]\n\trebase = true\n[rebase]\n\tautoStash = true\n[core]\n\tautocrlf = false\n\teol = lf\n";

    /// <summary>
    /// A pull looks whether git would damage the local changes, and git reads the settings again for the rebase. With the change
    /// in between git would put a line end of Windows into the binary file.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ItWaitsForAPullThatHasReadTheSettings(bool undoes)
    {
        byte[] binary = [0, 7, 0x0A, 8, 0x0A, 9, 0];
        _config.Text = undoes ? KeepsLineEndings.Replace("autocrlf = false", "autocrlf = true", StringComparison.Ordinal) : KeepsLineEndings;
        using var clones = new PulledRepository(binary);
        var id = undoes ? (await SetAsync(EditableSettingName.CoreAutoCrlf, "false")).Id : null;
        Task? change = null;
        GitSettingsService? settings = null;
        using var runner = new ObservedGitRunner(Runners.Create())
        {
            Meanwhile = request =>
            {
                if (request.Subcommand == "fetch")
                {
                    change = undoes ? settings!.UndoAsync(id!, Token) : settings!.ChangeAsync([new(EditableSettingName.CoreAutoCrlf, "true")], Token);
                }
            },
        };
        var writer = Writers.CreateTrusting(runner: runner);
        settings = _config.Create(writer: writer);
        await using var context = await Infrastructure.Repositories.OpenAsync(clones.Path);

        await RemoteService.PullAsync(writer, context, branch: null, PullMode.Default, progress: null, TimeSpan.FromMinutes(1), Token);
        await change.ShouldNotBeNull();

        clones.Binary.ShouldBe(binary);
        _config.Get("core.autocrlf").ShouldBe("true");
    }

    /// <summary>The same when another program changes the setting: the pull looks at it again before it changes files.</summary>
    [Fact]
    public async Task APullSeesWhatAnotherProgramHasChangedDuringTheTransfer()
    {
        byte[] binary = [0, 7, 0x0A, 8, 0x0A, 9, 0];
        _config.Text = KeepsLineEndings;
        using var clones = new PulledRepository(binary);
        using var runner = new ObservedGitRunner(Runners.Create())
        {
            Meanwhile = request =>
            {
                if (request.Subcommand == "fetch")
                {
                    GitCli.Expect(_config.Home, null, "config", "--global", "core.autocrlf", "true");
                }
            },
        };
        await using var context = await Infrastructure.Repositories.OpenAsync(clones.Path);

        await Should.ThrowAsync<BinaryAsTextException>(() =>
            RemoteService.PullAsync(Writers.CreateTrusting(runner: runner), context, branch: null, PullMode.Default, progress: null, TimeSpan.FromMinutes(1), Token));

        clones.Binary.ShouldBe(binary);
    }

    [Fact]
    public async Task AnUndoTakesBackOnlyWhatBurlWrote()
    {
        _config.Text = "[user]\n\tname = Bob Example\n";
        var first = await SetAsync(EditableSettingName.UserName, "Alice Example");
        _config.Text += "[core]\n\teditor = vim\n";

        (await Should.ThrowAsync<SettingsUndoException>(() => _config.Service.UndoAsync(first.Id!, Token))).Message.ShouldContain("changed since");
        await Should.ThrowAsync<SettingsUndoException>(() => _config.Service.UndoAsync("20240115T090000000-01234567", Token));
        await Should.ThrowAsync<SettingsUndoException>(() => _config.Service.UndoAsync("../" + first.Id, Token));

        _config.Text.ShouldContain("vim");
    }

    [Fact]
    public async Task TheEarlierFileIsPrivateAndExpires()
    {
        _config.Text = "[http \"https://example.com/\"]\n\textraHeader = \"Authorization: Bearer abc\"\n";
        var changed = await SetAsync(EditableSettingName.UserName, "Alice Example");
        var directory = Path.Combine(_config.State, changed.Id!);

        Directory.EnumerateFiles(directory).Select(Path.GetFileName).Order().ShouldBe(["config", "manifest.json"]);
        if (!OperatingSystem.IsWindows())
        {
            File.GetUnixFileMode(_config.State).ShouldBe(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            File.GetUnixFileMode(directory).ShouldBe(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            File.GetUnixFileMode(Path.Combine(directory, "config")).ShouldBe(UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        _config.CreateStore(TimeProvider.System).Prune();
        _config.Kept.ShouldBe(1);
        _config.CreateStore(new FakeTimeProvider(DateTimeOffset.UtcNow.AddDays(31))).Prune();
        _config.Kept.ShouldBe(0);
        (await Should.ThrowAsync<SettingsUndoException>(() => _config.Service.UndoAsync(changed.Id!, Token))).Message.ShouldContain("not kept");
    }

    [Fact]
    public async Task ReadAsync_SaysWhatHoldsAndWhereItComesFrom()
    {
        _config.Text = "[user]\n\tname = Bob Example\n[pull]\n\trebase = yes\n[fetch]\n\tprune\n[merge]\n\tconflictStyle = odd\n";

        var overview = await _config.Service.ReadAsync(Token);

        overview.File.ShouldBe(Path.Combine("~", ".gitconfig"));
        var here = Path.Combine("~", ".gitconfig");
        State(EditableSettingName.UserName).Current.ShouldBe(new SettingValue("Bob Example", SettingOrigin.AllRepositories, here));
        State(EditableSettingName.UserName).Otherwise.ShouldBe(new SettingValue(null, SettingOrigin.Default, null));
        State(EditableSettingName.UserEmail).Current.ShouldBe(new SettingValue(null, SettingOrigin.Default, null));
        State(EditableSettingName.UserEmail).Otherwise.ShouldBeNull();
        State(EditableSettingName.PullRebase).Current.Value.ShouldBe("true");
        State(EditableSettingName.FetchPrune).Current.Value.ShouldBe("true");
        State(EditableSettingName.FetchPrune).Otherwise.ShouldBe(new SettingValue("false", SettingOrigin.Default, null));
        State(EditableSettingName.MergeConflictStyle).Current.Value.ShouldBe("odd");

        EditableSettingState State(EditableSettingName name) => overview.Editable.Single(setting => setting.Name == name);
    }

    [Fact]
    public async Task ReadAsync_ListsEverythingWithoutSecrets()
    {
        _config.Text = """
            [core]
                pager = less
                pager = more
            [alias]
                st = status
                all = !git add --all
            [credential]
                helper = store
                helper = cache
            [credential "https://example.com"]
                helper = !f() { echo password=hidden1; }; f
            [http "https://bob:hidden2@example.com/"]
                extraHeader = "Authorization: Basic hidden3"
                proxy = http://bob:hidden4@proxy.example.com
            [url "https://hidden5@github.com/"]
                insteadOf = git@github.com:
            [sendemail]
                smtpPass = hidden6
            [github]
                oauth = ghp_hidden7
            [user]
                name = Bob Example

            """;

        var overview = await _config.Service.ReadAsync(Token);

        overview.All.Select(setting => (setting.Key, setting.Value, setting.IsOverridden, setting.RunsProgram)).ShouldBe(
        [
            ("core.pager", "less", true, true),
            ("core.pager", "more", false, true),
            ("alias.st", "status", false, false),
            ("alias.all", "!git …", false, true),
            ("credential.helper", "store", false, true),
            ("credential.helper", "cache", false, true),
            ("credential.https://example.com.helper", null, false, true),
            ("http.https://••••••••@example.com/.extraheader", null, false, false),
            ("http.https://••••••••@example.com/.proxy", "http://••••••••@proxy.example.com", false, false),
            ("url.https://••••••••@github.com/.insteadof", "git@github.com:", false, false),
            ("sendemail.smtppass", null, false, false),
            ("github.oauth", null, false, false),
            ("user.name", "Bob Example", false, false),
        ]);
        overview.All.ShouldAllBe(setting => setting.Origin == SettingOrigin.AllRepositories && setting.File == Path.Combine("~", ".gitconfig"));
    }

    [Fact]
    public async Task ARepositoryInTheHomeDirectoryDoesNotMatter()
    {
        _config.Text = "[user]\n\tname = Bob Example\n";
        GitCli.Expect(_config.Home, null, "init", "--quiet");
        GitCli.Expect(_config.Home, null, "config", "user.name", "Repository Example");
        GitCli.Expect(Path.GetDirectoryName(_config.State)!, null, "init", "--quiet");
        GitCli.Expect(Path.GetDirectoryName(_config.State)!, null, "config", "user.name", "State Example");

        (await StateOfAsync(EditableSettingName.UserName)).Current.Value.ShouldBe("Bob Example");
        await SetAsync(EditableSettingName.UserName, "Alice Example");

        _config.Get("user.name").ShouldBe("Alice Example");
        GitCli.Expect(_config.Home, null, "config", "--local", "user.name").ShouldBe("Repository Example");
    }

    private List<string> Listed() => [.. GitCli.Expect(_config.Home, null, "config", "--file", _config.File, "--list", "-z").Split('\0')];
}
