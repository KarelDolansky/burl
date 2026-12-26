using Burl.Core.Git;
using Burl.Core.Refs;
using Burl.Core.Repositories;
using Burl.Core.Staging;
using Burl.Core.Tests.Infrastructure;
using Burl.Core.Writing;
using Burl.Testing;

namespace Burl.Core.Tests.Refs;

/// <summary>After a power failure the file with the packed refs, or the list of the reftables, is empty or cut off.</summary>
public sealed class DamagedRefFilesTests : IDisposable
{
    private readonly TestRepository _repository = TestRepository.Create();
    private readonly RepositoryWriter _writer = Writers.CreateTrusting();

    public void Dispose() => _repository.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string PackedRefs => Path.Combine(_repository.GitDirectory, "packed-refs");

    private Task<RepositoryContext> OpenAsync() => Infrastructure.Repositories.OpenAsync(_repository.Path);

    private string Refs() => _repository.Git("for-each-ref", "--format=%(objectname) %(refname)", "refs/heads");

    /// <returns>The branches with their commits.</returns>
    private string Fill()
    {
        _repository.WriteFile("a.txt", "one\n").Commit("One");
        _repository.Git("branch", "early");
        _repository.WriteFile("a.txt", "two\n").Commit("Two");
        _repository.Git("branch", "feat/late");
        _repository.Git("tag", "v1");
        _repository.WriteFile("a.txt", "mine\n");
        return Refs();
    }

    private string FillAndPack()
    {
        Assert.SkipUnless(_repository.HasRefFiles, "The refs are not in files.");
        var refs = Fill();
        _repository.Git("pack-refs", "--all");
        return refs;
    }

    private async Task<RefsDamagedException> EnsureNothingIsWrittenAsync()
    {
        await using var context = await OpenAsync();
        var index = File.ReadAllBytes(Path.Combine(_repository.GitDirectory, "index"));

        await Should.ThrowAsync<RefsDamagedException>(() => StagingService.StageAsync(_writer, context, ["a.txt"], Token));
        await Should.ThrowAsync<RefsDamagedException>(() => StatusService.GetStatusAsync(context, Token));

        File.ReadAllBytes(Path.Combine(_repository.GitDirectory, "index")).ShouldBe(index);
        return await Should.ThrowAsync<RefsDamagedException>(() => RefService.ListAsync(context, Token));
    }

    private void Run(RefsDamagedException damaged)
    {
        foreach (var command in damaged.Lines)
        {
            _repository.Git(command.Split(' ')[1..]);
        }
    }

    [Fact]
    public async Task EmptyPackedRefs_AreReportedWithTheCommandsThatBringTheBranchesBack()
    {
        var before = FillAndPack();
        File.WriteAllBytes(PackedRefs, []);
        Refs().ShouldBeEmpty();

        var damaged = await EnsureNothingIsWrittenAsync();
        damaged.File.ShouldBe("packed-refs");
        damaged.Lines.Count.ShouldBe(4);
        Run(damaged);
        File.Delete(PackedRefs);

        Refs().ShouldBe(before);
        await using var context = await OpenAsync();
        (await StatusService.GetStatusAsync(context, Token)).Changes.Unstaged.ShouldBe(1);
        await StagingService.StageAsync(_writer, context, ["a.txt"], Token);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PackedRefsThatAreCutOff_KeepTheirWholeLines(bool hasZeros)
    {
        var before = FillAndPack();
        var content = File.ReadAllText(PackedRefs);
        var whole = content[..(content.IndexOf("refs/heads/early\n", StringComparison.Ordinal) + "refs/heads/early\n".Length)];
        File.WriteAllText(PackedRefs, whole + (hasZeros ? new string('\0', content.Length - whole.Length) : content.Substring(whole.Length, 20)));
        _repository.TryGit("for-each-ref").ExitCode.ShouldBe(128);

        var damaged = await EnsureNothingIsWrittenAsync();
        damaged.Lines.ShouldNotContain(line => line.Contains("early", StringComparison.Ordinal));
        File.WriteAllText(PackedRefs, whole);
        Run(damaged);

        Refs().ShouldBe(before);
    }

    [Fact]
    public async Task ABranchThatGotLostBesideTheCurrentOne_StopsWritesButNotTheStatus()
    {
        FillAndPack();
        _repository.Git("commit", "--quiet", "--allow-empty", "--message=Three");
        File.WriteAllBytes(PackedRefs, []);
        await using var context = await OpenAsync();

        (await StatusService.GetStatusAsync(context, Token)).Branch.Head.ShouldBe("main");
        (await Should.ThrowAsync<RefsDamagedException>(() => StagingService.StageAsync(_writer, context, ["a.txt"], Token)))
            .Lines.ShouldNotContain(line => line.StartsWith("git branch main ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task EmptyPackedRefs_AreNoDamageWhenNoRefIsMissing()
    {
        Assert.SkipUnless(_repository.HasRefFiles, "The refs are not in files.");
        Fill();
        File.WriteAllBytes(PackedRefs, []);
        await using var context = await OpenAsync();

        await StagingService.StageAsync(_writer, context, ["a.txt"], Token);

        (await RefService.ListAsync(context, Token)).Refs.Count.ShouldBe(4);
    }

    [Fact]
    public async Task ANameThatAShellCouldRun_IsInNoCommand()
    {
        FillAndPack();
        _repository.Git("branch", "a;b");
        _repository.Git("branch", "$(c)");
        _repository.Git("pack-refs", "--all");
        File.WriteAllBytes(PackedRefs, []);

        var lines = (await EnsureNothingIsWrittenAsync()).Lines;

        lines.ShouldNotContain(line => line.Contains(';', StringComparison.Ordinal) || line.Contains('$', StringComparison.Ordinal));
        lines.ShouldContain(line => line.StartsWith("# 2 more ", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnEmptyListOfReftables_IsReportedWithItsLines(bool isEmpty)
    {
        Assert.SkipUnless(InstalledGit.Version >= new GitVersion(2, 45, 0), "Older git has no reftable format.");
        _repository.Recreate();
        TestDirectory.Delete(_repository.GitDirectory);
        _repository.Git("init", "--quiet", "--ref-format=reftable", "--initial-branch=main");
        _repository.Git("config", "user.name", "Alice Example");
        _repository.Git("config", "user.email", "alice@example.com");
        Fill();
        var tables = Directory.GetFiles(Path.Combine(_repository.GitDirectory, "reftable"), "*.ref").Select(file => (Path: file, Content: File.ReadAllBytes(file))).ToList();
        _repository.Git("branch", "last");
        foreach (var merged in tables.Where(table => !File.Exists(table.Path)))
        {
            File.WriteAllBytes(merged.Path, merged.Content);
        }

        var before = Refs();
        var list = Path.Combine(_repository.GitDirectory, "reftable", "tables.list");
        var content = File.ReadAllText(list);
        File.WriteAllBytes(list, isEmpty ? [] : new byte[content.Length]);

        await using var context = await OpenAsync();
        var damaged = await Should.ThrowAsync<RefsDamagedException>(() => StagingService.StageAsync(_writer, context, ["a.txt"], Token));

        damaged.File.ShouldBe("reftable/tables.list");
        File.WriteAllText(list, string.Join('\n', damaged.Lines) + "\n");
        File.ReadAllText(list).ShouldBe(content);
        Refs().ShouldBe(before);
    }
}
