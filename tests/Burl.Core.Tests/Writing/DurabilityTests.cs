using Burl.Core.Branches;
using Burl.Core.Committing;
using Burl.Core.Git;
using Burl.Core.Parsing;
using Burl.Core.Staging;
using Burl.Core.Storage;
using Burl.Core.Tests.Infrastructure;
using Burl.Core.Writing;
using Burl.Testing;

namespace Burl.Core.Tests.Writing;

public sealed class DurabilityTests : IDisposable
{
    private static readonly TimeSpan HookTimeout = TimeSpan.FromMinutes(1);

    private readonly TestRepository _repository = TestRepository.Create();
    private readonly RepositoryWriter _writer = Writers.CreateTrusting();

    public void Dispose() => _repository.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("2.36.0", true, "core.fsync=all", "core.fsync=all core.fsyncMethod=batch", "core.fsync=none")]
    [InlineData("2.36.0", false, "core.fsync=all", "core.fsync=all", "core.fsync=all")]
    [InlineData("2.35.8", true, "core.fsyncObjectFiles=true", "", "")]
    [InlineData("2.35.8", false, "core.fsyncObjectFiles=true", "core.fsyncObjectFiles=true", "core.fsyncObjectFiles=true")]
    public void Of_FlushesWhatTheVersionOfGitAndTheFileSystemCan(string version, bool flushesAsAWhole, string settings, string settingsForMany, string settingsForContents)
    {
        var durability = Durability.Of([], Capabilities(version), flushesAsAWhole);

        Text(durability.SettingsOf("add", writesMany: false)).ShouldBe(settings);
        Text(durability.SettingsOf("add", writesMany: true)).ShouldBe(settingsForMany);
        Text(durability.SettingsOf("hash-object", writesMany: false)).ShouldBe(settings);
        Text(durability.SettingsOf("hash-object", writesMany: true)).ShouldBe(settingsForContents);
        durability.FlushesAfterMany.ShouldBe(flushesAsAWhole);
    }

    [Theory]
    [InlineData("core.fsync", "none", true)]
    [InlineData("core.fsync", "committed", true)]
    [InlineData("core.fsync", "all", false)]
    [InlineData("core.fsyncmethod", "writeout-only", true)]
    [InlineData("core.fsyncobjectfiles", "false", true)]
    [InlineData("core.fsyncobjectfiles", "true", false)]
    [InlineData("core.fscache", "true", false)]
    public void Of_LeavesTheChoiceOfTheUser(string key, string value, bool isChoice)
    {
        var durability = Durability.Of([new ConfigEntry("global", "file:config", key, value)], Capabilities("2.50.0"), flushesAsAWhole: true);

        ReferenceEquals(durability, Durability.AsConfigured).ShouldBe(isChoice);
        Durability.AsConfigured.SettingsOf("hash-object", writesMany: true).ShouldBeEmpty();
    }

    [Theory]
    [InlineData(null, "all")]
    [InlineData("none", "none")]
    public async Task AWriteAndItsHooksRunWithTheSettings(string? configured, string expected)
    {
        Assert.SkipUnless(new GitCapabilities(InstalledGit.Version).Fsync, "git has no core.fsync before 2.36.");
        _repository.Git("config", "user.name", "Test");
        _repository.Git("config", "user.email", "test@example.com");
        if (configured is not null)
        {
            _repository.Git("config", "core.fsync", configured);
        }

        _repository.WriteHook("pre-commit", "#!/bin/sh\ngit config --get core.fsync > .git/seen\n");
        _repository.WriteFile("a.txt", "a\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await StagingService.StageAsync(_writer, context, ["a.txt"], Token);
        await CommitService.CommitAsync(_writer, context, "main", seen: null, "First", amends: null, HookTimeout, Token);

        (await File.ReadAllTextAsync(_repository.FullPath(".git/seen"), Token)).Trim().ShouldBe(expected);
    }

    [Theory]
    [InlineData(1, "")]
    [InlineData(DiskFlush.ManyFiles, "batch")]
    public async Task ManyFilesAreFlushedTogether(int count, string method)
    {
        Assert.SkipUnless(DiskFlush.CanFlushAsAWhole(_repository.Path), "The file system cannot be flushed as a whole.");
        Assert.SkipUnless(new GitCapabilities(InstalledGit.Version).Fsync, "git has no core.fsyncMethod before 2.36.");
        _repository.WriteFile(".gitattributes", "f0.txt filter=see\n");
        _repository.Git("config", "filter.see.clean", "git config --get core.fsyncMethod > .git/seen; cat");
        string[] paths = [.. Enumerable.Range(0, count).Select(i => $"f{i}.txt")];
        foreach (var path in paths)
        {
            _repository.WriteFile(path, path);
        }

        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await StagingService.StageAsync(_writer, context, paths, Token);

        (await File.ReadAllTextAsync(_repository.FullPath(".git/seen"), Token)).Trim().ShouldBe(method);
        _repository.Git("diff", "--cached", "--name-only").Split('\n').Length.ShouldBe(count);
    }

    [Fact]
    public async Task AnOlderGitGetsItsOwnSetting()
    {
        Assert.SkipWhen(new GitCapabilities(InstalledGit.Version).Fsync, "Newer git warns about the old setting.");
        _repository.WriteFile("a.txt", "a\n");
        _repository.Commit("First");
        _repository.WriteHook("post-checkout", "#!/bin/sh\ngit config --get core.fsyncObjectFiles > .git/seen\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await BranchService.CreateAsync(_writer, context, "topic", "refs/heads/main", switchTo: true, leftCommit: null, Token);

        (await File.ReadAllTextAsync(_repository.FullPath(".git/seen"), Token)).Trim().ShouldBe("true");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(DiskFlush.ManyFiles)]
    public async Task FilesAsync_LeavesFilesAsTheyAre(int count)
    {
        string[] files = [.. Enumerable.Range(0, count).Select(i => _repository.FullPath($"f{i}.txt"))];
        foreach (var file in files)
        {
            await File.WriteAllTextAsync(file, "content", Token);
        }

        File.SetAttributes(files[0], FileAttributes.ReadOnly);

        await DiskFlush.FilesAsync(files, Token);

        File.GetAttributes(files[0]).HasFlag(FileAttributes.ReadOnly).ShouldBeTrue();
        files.ShouldAllBe(file => File.ReadAllText(file) == "content");
    }

    /// <summary>The kernel reports success for the flush of any file system as a whole, also when it flushed nothing.</summary>
    [Theory]
    [InlineData("/proc")]
    [InlineData("/sys")]
    public void CanFlushAsAWhole_OnlyWhereItIsCertain(string directory)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Only Linux flushes a file system as a whole.");

        DiskFlush.CanFlushAsAWhole(directory).ShouldBeFalse();
        DiskFlush.CanFlushAsAWhole(_repository.FullPath("missing")).ShouldBeFalse();
        Should.NotThrow(() => DiskFlush.FileSystemOf(_repository.Path));
        Should.Throw<IOException>(() => DiskFlush.FileSystemOf(_repository.FullPath("missing")));
    }

    [Fact]
    public async Task FilesAsync_ReportsAFileThatIsNotThere() =>
        await Should.ThrowAsync<FileNotFoundException>(() => DiskFlush.FilesAsync([_repository.FullPath("missing.txt")], Token));

    private static GitCapabilities Capabilities(string version) =>
        new(GitVersion.TryParse("git version " + version, out var parsed) ? parsed : throw new ArgumentException(version, nameof(version)));

    private static string Text(IEnumerable<KeyValuePair<string, string>> settings) =>
        string.Join(' ', settings.Select(setting => $"{setting.Key}={setting.Value}"));
}
