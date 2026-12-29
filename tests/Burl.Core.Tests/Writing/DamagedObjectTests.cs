using Burl.Core.Committing;
using Burl.Core.Git;
using Burl.Core.Operations;
using Burl.Core.Repositories;
using Burl.Core.Staging;
using Burl.Core.Stashes;
using Burl.Core.Tests.Infrastructure;
using Burl.Core.Writing;
using Burl.Testing;

namespace Burl.Core.Tests.Writing;

/// <summary>
/// After a power failure the file of an object can be empty or half written. git takes the object for stored, and does not look at it
/// before it deletes the file with the only good content.
/// </summary>
public sealed class DamagedObjectTests : IDisposable
{
    private const string Mine = "mine\n";
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(1);
    private readonly TestRepository _repository = TestRepository.Create();
    private readonly TestBackups _backups = new();
    private readonly RepositoryWriter _writer = Writers.CreateTrusting();

    public DamagedObjectTests()
    {
        _repository.Git("config", "user.name", "Alice Example");
        _repository.Git("config", "user.email", "alice@example.com");
        _repository.WriteFile("a.txt", "first\n").WriteFile("work.txt", "work\n").Commit("First");
        _repository.WriteFile("a.txt", "base\n").Commit("Base");
        _repository.Git("switch", "--quiet", "--create", "topic");
        _repository.WriteFile("a.txt", "topic\n").WriteFile("topic.txt", "new\n").Commit("Topic");
        _repository.Git("switch", "--quiet", "main");
        _repository.WriteFile("main.txt", "main\n").Commit("Main");
        _repository.WriteFile("work.txt", Mine);
    }

    public void Dispose()
    {
        _backups.Dispose();
        _repository.Dispose();
    }

    public static TheoryData<string, ObjectDamage> WritesOfFiles
    {
        get
        {
            var data = new TheoryData<string, ObjectDamage>();
            foreach (var operation in new[] { "switch", "detach", "create", "reset", "merge", "rebase", "cherry-pick" })
            {
                foreach (var damage in Enum.GetValues<ObjectDamage>())
                {
                    data.Add(operation, damage);
                }
            }

            return data;
        }
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private Task<RepositoryContext> OpenAsync() => Infrastructure.Repositories.OpenAsync(_repository.Path);

    private string Read(string path) => File.ReadAllText(_repository.FullPath(path));

    private string State() => string.Join('\n', _repository.Git("status", "--porcelain=v2", "--branch"), _repository.Git("for-each-ref"), _repository.Git("stash", "list"));

    private void Damage(string revision, ObjectDamage damage) => _repository.DamageObject(_repository.Git("rev-parse", revision), damage);

    [Theory]
    [MemberData(nameof(WritesOfFiles))]
    public async Task Write_DoesNotReplaceTheOnlyGoodCopy(string operation, ObjectDamage damage)
    {
        WriteOperations.Prepare(operation, _repository);
        Damage("HEAD:a.txt", damage);
        await using var context = await OpenAsync();
        var before = State();

        var failure = await Should.ThrowAsync<DamagedContentsException>(() => WriteOperations.RunAsync(operation, _repository, context, _backups, _writer));

        failure.Paths.ShouldBe(["a.txt"]);
        Read("a.txt").ShouldBe("base\n");
        State().ShouldBe(before);
    }

    [Theory]
    [MemberData(nameof(WritesOfFiles))]
    public async Task Write_DoesNotStartWhenGitCannotReadTheNewContent(string operation, ObjectDamage damage)
    {
        WriteOperations.Prepare(operation, _repository);
        Damage("topic:topic.txt", damage);
        await using var context = await OpenAsync();
        var before = State();

        var failure = await Should.ThrowAsync<DamagedContentsException>(() => WriteOperations.RunAsync(operation, _repository, context, _backups, _writer));

        failure.Paths.ShouldBe(["topic.txt"]);
        Read("a.txt").ShouldBe("base\n");
        State().ShouldBe(before);
    }

    [Theory]
    [InlineData("stage", ObjectDamage.Empty)]
    [InlineData("stage", ObjectDamage.Zeros)]
    [InlineData("stage", ObjectDamage.Half)]
    [InlineData("stage", ObjectDamage.HalfZeros)]
    [InlineData("commit", ObjectDamage.Empty)]
    [InlineData("commit", ObjectDamage.Zeros)]
    [InlineData("commit", ObjectDamage.Half)]
    [InlineData("commit", ObjectDamage.HalfZeros)]
    [InlineData("stash", ObjectDamage.Empty)]
    [InlineData("stash", ObjectDamage.Zeros)]
    [InlineData("stash", ObjectDamage.Half)]
    [InlineData("stash", ObjectDamage.HalfZeros)]
    public async Task Write_StoresNothingWhileGitTakesADamagedObjectForStored(string operation, ObjectDamage damage)
    {
        var id = _repository.Git("hash-object", "-w", "work.txt");
        if (operation == "commit")
        {
            _repository.Git("add", "work.txt");
        }

        _repository.DamageObject(id, damage);
        await using var context = await OpenAsync();
        var before = State();

        var failure = await Should.ThrowAsync<DamagedObjectsException>(() => StoreAsync(operation, context));

        failure.Paths.ShouldBe([$"objects/{id[..2]}/{id[2..]}"]);
        await Should.ThrowAsync<DamagedObjectsException>(() => StoreAsync(operation, context));
        Read("work.txt").ShouldBe(Mine);
        State().ShouldBe(before);

        // What the message says to do.
        File.Move(Path.Combine(_repository.GitDirectory, failure.Paths[0]), Path.Combine(_repository.GitDirectory, "damaged"));
        if (operation == "commit")
        {
            await StagingService.UnstageAsync(_writer, context, ["work.txt"], Token);
            await StagingService.StageAsync(_writer, context, ["work.txt"], Token);
        }

        await StoreAsync(operation, context);
        var stored = operation switch { "stage" => ":work.txt", "commit" => "HEAD:work.txt", _ => "stash@{0}:work.txt" };
        _repository.Git("show", stored).ShouldBe(Mine.TrimEnd());
    }

    [Theory]
    [InlineData("merge")]
    [InlineData("rebase")]
    [InlineData("cherry-pick")]
    [InlineData("revert")]
    public async Task Write_StoresNoCommitsBesideADamagedObject(string operation)
    {
        _repository.Git("restore", "work.txt");
        WriteOperations.Prepare(operation, _repository);
        _repository.DamageObject(_repository.Git("commit-tree", "-m", "Lost", "HEAD^{tree}"), ObjectDamage.Empty);
        await using var context = await OpenAsync();
        var before = State();

        await Should.ThrowAsync<DamagedObjectsException>(() => WriteOperations.RunAsync(operation, _repository, context, _backups, _writer));

        State().ShouldBe(before);
    }

    [Fact]
    public async Task Abort_WorksBesideADamagedObject()
    {
        _repository.Git("restore", "work.txt");
        _repository.WriteFile("a.txt", "main\n").Commit("Conflict");
        var before = State();
        _repository.TryGit("merge", "topic").ExitCode.ShouldBe(1);
        _repository.DamageObject(_repository.Git("commit-tree", "-m", "Lost", "HEAD^{tree}"), ObjectDamage.Empty);
        await using var context = await OpenAsync();
        await Should.ThrowAsync<DamagedObjectsException>(() => StagingService.StageAsync(_writer, context, ["a.txt"], Token));

        await OperationSteps.AbortAsync(_writer, _backups.Store, context, withoutBackup: false, Token);

        State().ShouldBe(before);
        Read("a.txt").ShouldBe("main\n");
    }

    [Fact]
    public async Task ADamagedObjectAddedBesideCheckedOnes_IsFound()
    {
        await using var context = await OpenAsync();
        await StagingService.StageAsync(_writer, context, ["work.txt"], Token);
        var lost = Enumerable.Range(0, 10_000).Select(IdOf).First(id => Directory.Exists(Path.Combine(_repository.GitDirectory, "objects", id[..2])));
        _repository.Git("hash-object", "-w", "lost.txt").ShouldBe(lost);
        _repository.DamageObject(lost, ObjectDamage.Empty);

        var failure = await Should.ThrowAsync<DamagedObjectsException>(() => StoreAsync("commit", context));

        failure.Paths.ShouldBe([$"objects/{lost[..2]}/{lost[2..]}"]);

        string IdOf(int number) => _repository.WriteFile("lost.txt", $"{number}\n").Git("hash-object", "lost.txt");
    }

    /// <summary>A power failure can leave a file longer or shorter than what was written, and git reads neither.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(4096)]
    [InlineData(-1)]
    [InlineData(-4)]
    [InlineData(-5)]
    public async Task ObjectWithTheWrongEnd_StopsAWriteToo(int added)
    {
        var id = _repository.Git("hash-object", "-w", "work.txt");
        var file = _repository.ObjectFile(id);
        var content = await File.ReadAllBytesAsync(file, Token);
        File.SetAttributes(file, FileAttributes.Normal);
        await File.WriteAllBytesAsync(file, added > 0 ? [.. content, .. new byte[added]] : content[..^-added], Token);
        _repository.TryGit("fsck", "--no-dangling").ExitCode.ShouldNotBe(0);
        await using var context = await OpenAsync();

        var failure = await Should.ThrowAsync<DamagedObjectsException>(() => StoreAsync("stage", context));

        failure.Paths.ShouldBe([$"objects/{id[..2]}/{id[2..]}"]);
    }

    /// <summary>A copy to a disk that knows no case, and back, can change the case of names. git finds the object only there.</summary>
    [Fact]
    public async Task ObjectWithANameInUpperCase_IsNotDamaged()
    {
        var id = Enumerable.Range(0, 1000)
            .Select(number => _repository.WriteFile("other.txt", $"{number}\n").Git("hash-object", "-w", "other.txt"))
            .First(id => char.IsAsciiLetter(id[0]) && Directory.EnumerateFiles(Path.GetDirectoryName(_repository.ObjectFile(id))!).Count() == 1);
        var directory = Path.GetDirectoryName(_repository.ObjectFile(id))!;
        Directory.Move(directory, directory + "-");
        Directory.Move(directory + "-", Path.Combine(_repository.GitDirectory, "objects", id[..2].ToUpperInvariant()));
        await using var context = await OpenAsync();

        (await new LooseObjects(context.CommonDirectory).ScanAsync(Token)).Damaged.ShouldBeEmpty();
        await StoreAsync("stage", context);
    }

    [Fact]
    public async Task FilesThatAreNoObjects_DoNotMatter()
    {
        var id = _repository.Git("rev-parse", "HEAD");
        foreach (var name in new[] { $"{id[..2]}/tmp_obj_AbCdEf", "pack/tmp_pack_AbCdEf", "info/alternates", $"zz/{id[2..]}", $"{id[..2]}/{id[3..]}" })
        {
            _repository.WriteFile($".git/objects/{name}", string.Empty);
        }

        await using var context = await OpenAsync();

        await StoreAsync("stage", context);

        _repository.Git("show", ":work.txt").ShouldBe(Mine.TrimEnd());
    }

    private Task StoreAsync(string operation, RepositoryContext context) => operation switch
    {
        "stage" => StagingService.StageAsync(_writer, context, ["work.txt"], Token),
        "commit" => CommitService.CommitAsync(_writer, context, "main", seen: null, "Work", amends: null, Timeout, Token),
        "stash" => StashWriteService.PushAsync(_writer, context, message: null, includeUntracked: true, evenIfFiltered: false, Token),
        _ => throw new ArgumentOutOfRangeException(nameof(operation), operation, null),
    };
}
