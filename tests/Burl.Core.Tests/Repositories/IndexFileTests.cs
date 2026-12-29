using Burl.Core.Committing;
using Burl.Core.Repositories;
using Burl.Core.Tests.Infrastructure;
using Burl.Core.Writing;
using Burl.Testing;

namespace Burl.Core.Tests.Repositories;

/// <summary>git does not look at the checksum of the index, so Burl has to notice one that a power failure has damaged.</summary>
public sealed class IndexFileTests : IDisposable
{
    private readonly TestRepository _repository = TestRepository.Create();

    public IndexFileTests()
    {
        _repository.Git("config", "user.name", "Alice Example");
        _repository.Git("config", "user.email", "alice@example.com");
        _repository.WriteFile("a.txt", "a\n").WriteFile("folder/b.txt", "b\n").WriteFile("folder/deep/c.txt", "c\n").WriteFile("other/long name.txt", "d\n").Commit("One");
    }

    public void Dispose() => _repository.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string File => Path.Combine(_repository.GitDirectory, IndexFile.Name);

    private Task<bool> IsDamagedAsync() => new IndexFile(_repository.GitDirectory).IsDamagedAsync(Token);

    [Theory]
    [InlineData("index.version", "2")]
    [InlineData("index.version", "4")]
    [InlineData("index.skipHash", "true")]
    [InlineData("core.untrackedCache", "true")]
    public async Task Whole_index_is_told_from_one_cut_off_or_filled_with_zeros_at_any_place(string setting, string value)
    {
        _repository.Git("config", setting, value);
        _repository.WriteFile("new.txt", "new\n").WriteFile("marked.txt", "marked\n").Git("add", "new.txt");
        _repository.Git("add", "--intent-to-add", "marked.txt");
        _repository.Git("update-index", "--force-write-index");
        _repository.Git("status");
        (await IsDamagedAsync()).ShouldBeFalse();
        var whole = await System.IO.File.ReadAllBytesAsync(File, Token);
        var endOfEntries = whole.AsSpan().IndexOf("TREE"u8);
        endOfEntries.ShouldBePositive();

        for (var length = 0; length < whole.Length; length++)
        {
            await System.IO.File.WriteAllBytesAsync(File, whole[..length], Token);
            (await IsDamagedAsync()).ShouldBeTrue($"cut off after {length} of {whole.Length} bytes");

            if (length < endOfEntries)
            {
                await System.IO.File.WriteAllBytesAsync(File, [.. whole[..length], .. new byte[whole.Length - length]], Token);
                (await IsDamagedAsync()).ShouldBeTrue($"zeros after {length} of {whole.Length} bytes");
            }
        }

        await System.IO.File.WriteAllBytesAsync(File, whole, Token);
        (await IsDamagedAsync()).ShouldBeFalse();
    }

    [Fact]
    public async Task Split_index_is_damaged_when_the_shared_part_is()
    {
        _repository.Git("config", "splitIndex.maxPercentChange", "100");
        _repository.Git("update-index", "--split-index");
        _repository.WriteFile("new.txt", "new\n").Git("add", "new.txt");
        (await IsDamagedAsync()).ShouldBeFalse();

        var shared = Directory.GetFiles(_repository.GitDirectory, "sharedindex.*").ShouldHaveSingleItem();
        System.IO.File.SetAttributes(shared, FileAttributes.Normal);
        var content = await System.IO.File.ReadAllBytesAsync(shared, Token);
        await System.IO.File.WriteAllBytesAsync(shared, content[..(content.Length / 2)], Token);

        (await IsDamagedAsync()).ShouldBeTrue();
    }

    [Fact]
    public async Task Index_of_a_repository_with_long_ids_is_whole()
    {
        TestDirectory.Delete(_repository.GitDirectory);
        _repository.Git("init", "--quiet", "--object-format=sha256");
        _repository.Git("add", "a.txt");

        (await IsDamagedAsync()).ShouldBeFalse();

        var content = await System.IO.File.ReadAllBytesAsync(File, Token);
        await System.IO.File.WriteAllBytesAsync(File, content[..^1], Token);
        (await IsDamagedAsync()).ShouldBeTrue();
    }

    [Fact]
    public async Task Repository_without_an_index_has_no_damaged_one()
    {
        System.IO.File.Delete(File);

        (await IsDamagedAsync()).ShouldBeFalse();
    }

    [Fact]
    public async Task Index_that_got_damaged_later_is_noticed()
    {
        var index = new IndexFile(_repository.GitDirectory);
        await index.EnsureWholeAsync(Token);
        var content = await System.IO.File.ReadAllBytesAsync(File, Token);

        await System.IO.File.WriteAllBytesAsync(File, content[..(content.Length / 2)], Token);

        await Should.ThrowAsync<IndexDamagedException>(() => index.EnsureWholeAsync(Token));
    }

    [Fact]
    public async Task Files_that_a_cut_off_index_does_not_name_are_neither_shown_as_deleted_nor_left_out_of_a_commit()
    {
        _repository.WriteFile("a.txt", "changed\n").Git("add", "a.txt");
        await using var repository = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var head = _repository.Git("rev-parse", "HEAD");
        await System.IO.File.WriteAllBytesAsync(File, CutAfterAnEntryThatGitAccepts(await System.IO.File.ReadAllBytesAsync(File, Token)), Token);

        await Should.ThrowAsync<IndexDamagedException>(() => StatusService.GetStatusAsync(repository, Token));
        await Should.ThrowAsync<IndexDamagedException>(() => CommitAsync(repository));

        _repository.Git("rev-parse", "HEAD").ShouldBe(head);
    }

    /// <summary>The longest beginning, filled up with zeros or not, that git reads without an error although entries are missing.</summary>
    private byte[] CutAfterAnEntryThatGitAccepts(byte[] whole)
    {
        for (var length = whole.Length * 3 / 4; length > whole.Length / 4; length--)
        {
            System.IO.File.WriteAllBytes(File, whole[..length]);
            if (_repository.TryGit("ls-files", "--stage") is { ExitCode: 0 })
            {
                return whole[..length];
            }
        }

        throw new InvalidOperationException("git notices each damage.");
    }

    private static Task<CommitResult> CommitAsync(RepositoryContext repository) =>
        OperationSteps.CommitAsync(Writers.CreateTrusting(), repository, "main", "Two", TimeSpan.FromMinutes(1), Token);
}
