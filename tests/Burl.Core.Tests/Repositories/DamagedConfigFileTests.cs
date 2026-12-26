using Burl.Core.Git;
using Burl.Core.Refs;
using Burl.Core.Repositories;
using Burl.Core.Staging;
using Burl.Core.Tests.Infrastructure;
using Burl.Core.Writing;
using Burl.Testing;

namespace Burl.Core.Tests.Repositories;

/// <summary>After a power failure the config of the repository is empty or full of zeros.</summary>
public sealed class DamagedConfigFileTests : IDisposable
{
    private readonly TestRepository _repository = TestRepository.Create();
    private readonly RepositoryWriter _writer = Writers.CreateTrusting();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Config => Path.Combine(_repository.GitDirectory, "config");

    public void Dispose() => _repository.Dispose();

    private Task<RepositoryContext> OpenAsync() => Infrastructure.Repositories.OpenAsync(_repository.Path);

    /// <summary>Without <c>core.symlinks</c>: on Windows it is false without the setting too.</summary>
    private string Settings() => string.Join('\n', File.ReadAllLines(Config).Where(line => !line.Contains("symlinks", StringComparison.Ordinal)));

    private void Create(params string[] formats)
    {
        Assert.SkipWhen(formats.Any(format => format.StartsWith("--ref-format", StringComparison.Ordinal)) && InstalledGit.Version < new GitVersion(2, 45, 0), "Older git has no reftable format.");
        TestDirectory.Delete(_repository.GitDirectory);
        _repository.Git(["init", "--quiet", "--initial-branch=main", .. formats]);
        _repository.WriteFile("a.txt", "one\n").Commit("One");
        _repository.Git("remote", "add", "origin", "https://example.com/project.git");
        _repository.Git("update-ref", "refs/remotes/origin/main", "HEAD");
        _repository.Git("remote", "remove", "origin");
        _repository.Git("update-ref", "refs/remotes/origin/main", "HEAD");
        _repository.WriteFile("a.txt", "mine\n");
    }

    private void Run(ConfigDamagedException damaged)
    {
        File.Delete(damaged.File);
        damaged.Folder.ShouldBe(Path.GetFullPath(_repository.Git("rev-parse", "--show-toplevel")));
        foreach (var command in damaged.Commands.Where(command => !command.Contains('<', StringComparison.Ordinal)))
        {
            _repository.Git(command.Split(' ')[1..]);
        }
    }

    [Theory]
    [InlineData]
    [InlineData("--object-format=sha256")]
    [InlineData("--ref-format=reftable")]
    [InlineData("--object-format=sha256", "--ref-format=files")]
    public async Task AnEmptyConfig_StopsWritesUntilTheCommandsMadeItAgain(params string[] formats)
    {
        Create(formats);
        var before = Settings();
        var refs = _repository.Git("for-each-ref");
        var needsSettings = _repository.Git("rev-parse", "HEAD").Length > 40 || !_repository.HasRefFiles;
        await using var context = await OpenAsync();
        File.WriteAllBytes(Config, []);

        var damaged = await Should.ThrowAsync<ConfigDamagedException>(() => StagingService.StageAsync(_writer, context, ["a.txt"], Token));

        if (needsSettings)
        {
            await Should.ThrowAsync<ConfigDamagedException>(() => StatusService.GetStatusAsync(context, Token));
        }

        damaged.File.ShouldBe(Config);
        if (_repository.HasRefFiles)
        {
            damaged.Commands.ShouldContain("git remote add origin <address>");
        }

        Run(damaged);
        Settings().ShouldBe(before);
        _repository.Git("for-each-ref").ShouldBe(refs);
        await using var again = await OpenAsync();
        await StagingService.StageAsync(_writer, again, ["a.txt"], Token);
        (await StatusService.GetStatusAsync(again, Token)).Changes.Staged.ShouldBe(1);
    }

    [Fact]
    public async Task AnEmptyConfig_DoesNotStopReading()
    {
        Create("--object-format=sha1");
        Assert.SkipUnless(_repository.HasRefFiles, "git needs the setting that says where the refs are.");
        File.WriteAllBytes(Config, []);
        await using var context = await OpenAsync();

        (await StatusService.GetStatusAsync(context, Token)).Changes.Unstaged.ShouldBe(1);
        (await RefService.ListAsync(context, Token)).Refs.Count.ShouldBe(2);
    }

    [Fact]
    public async Task AConfigOfZeros_CannotBeOpenedUntilTheCommandsMadeItAgain()
    {
        Create();
        var before = Settings();
        File.WriteAllBytes(Config, new byte[200]);
        _repository.TryGit("status").ExitCode.ShouldBe(128);

        Run(await Should.ThrowAsync<ConfigDamagedException>(OpenAsync));

        Settings().ShouldBe(before);
        await using var context = await OpenAsync();
    }

    [Theory]
    [InlineData("sha1", true)]
    [InlineData("sha1", false)]
    [InlineData("sha256", true)]
    [InlineData("sha256", false)]
    public async Task TheFormatOfTheObjects_IsKnownWithoutAReflog(string format, bool isPacked)
    {
        Create("--object-format=" + format);
        if (isPacked)
        {
            _repository.Git("gc", "--quiet");
        }

        await using var context = await OpenAsync();
        TestDirectory.Delete(Path.Combine(_repository.GitDirectory, "logs"));
        File.WriteAllBytes(Config, []);

        Should.Throw<ConfigDamagedException>(() => DamagedConfigFile.EnsureNone(context)).Commands[0].ShouldStartWith($"git init --object-format={format}");
    }

    [Fact]
    public async Task ALinkedWorktree_LeadsToTheMainOne()
    {
        Create();
        var worktree = Path.Combine(_repository.GitDirectory, "linked");
        _repository.Git("worktree", "add", "--quiet", "-b", "side", worktree);
        await using var context = await Infrastructure.Repositories.OpenAsync(worktree);
        File.WriteAllBytes(Config, []);

        var damaged = await Should.ThrowAsync<ConfigDamagedException>(() => StagingService.StageAsync(_writer, context, ["a.txt"], Token));

        damaged.Folder.ShouldBe(_repository.Path);
        damaged.Commands[0].ShouldNotContain("--bare");
    }

    [Fact]
    public async Task ABareRepository_IsMadeBareAgain()
    {
        Create();
        var bare = Path.Combine(_repository.GitDirectory, "bare.git");
        _repository.Git("clone", "--quiet", "--bare", _repository.Path, bare);
        await using var context = await Infrastructure.Repositories.OpenAsync(bare);
        File.WriteAllBytes(Path.Combine(bare, "config"), []);

        var damaged = Should.Throw<ConfigDamagedException>(() => DamagedConfigFile.EnsureNone(context));

        damaged.Folder.ShouldBe(bare);
        damaged.Commands[0].ShouldEndWith(" --bare");
    }

    [Theory]
    [InlineData("origin", true)]
    [InlineData("feat/añadir-2.0_x+=", true)]
    [InlineData("", false)]
    [InlineData("-x", false)]
    [InlineData("a b", false)]
    [InlineData("a;b", false)]
    [InlineData("a$b", false)]
    [InlineData("a`b", false)]
    [InlineData("a|b", false)]
    [InlineData("a&b", false)]
    [InlineData("a,b", false)]
    [InlineData("a'b", false)]
    [InlineData("a\n", false)]
    public void IsPlain_IsOneWordForEveryShell(string text, bool isPlain) => ShellWord.IsPlain(text).ShouldBe(isPlain);
}
