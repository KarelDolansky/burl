using System.Text;
using Burl.Core.Repair;
using Burl.Core.Tests.Infrastructure;
using Burl.Testing;

namespace Burl.Core.Tests.Repair;

public sealed class StoredDirectoriesTests : IDisposable
{
    private readonly TestRepository _repository = TestRepository.Create();

    public StoredDirectoriesTests()
    {
        foreach (var name in new[] { "a", "b", "c", "d" })
        {
            _repository.WriteFile($"{name}/{name}.txt", $"{name}\n");
        }

        _repository.Commit("First");
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _repository.Dispose();

    private string IdOf(string directory) => _repository.Git("rev-parse", $"HEAD:{directory}");

    private static string[]? NamesIn(StoredDirectories directories, string id) => directories[id]?.Select(item => item.Name).ToArray();

    [Theory]
    [InlineData(ObjectDamage.Empty)]
    [InlineData(ObjectDamage.Zeros)]
    [InlineData(ObjectDamage.Half)]
    [InlineData(ObjectDamage.HalfZeros)]
    [InlineData(ObjectDamage.Deleted)]
    public async Task ReadAsync_ReadsTheOthersWhenGitCannotReadSome(ObjectDamage damage)
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var damaged = new[] { IdOf("a"), IdOf("c") };
        foreach (var id in damaged)
        {
            _repository.DamageObject(id, damage);
        }

        foreach (var isKnown in new[] { true, false })
        {
            var directories = new StoredDirectories(new ObjectBatch(context, Token), id => isKnown && damaged.Contains(id), damaged[0].Length, Token);
            await directories.ReadAsync([IdOf("a"), IdOf("b"), IdOf("c"), IdOf("d"), IdOf("b")]);

            NamesIn(directories, IdOf("a")).ShouldBeNull();
            NamesIn(directories, IdOf("b")).ShouldBe(["b.txt"]);
            NamesIn(directories, IdOf("c")).ShouldBeNull();
            NamesIn(directories, IdOf("d")).ShouldBe(["d.txt"]);
        }
    }

    [Fact]
    public async Task ReadAsync_DoesNotTakeTheContentOfAnotherDirectory()
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var (id, other) = (IdOf("a"), IdOf("b"));
        var file = _repository.ObjectFile(id);
        File.SetAttributes(file, FileAttributes.Normal);
        File.WriteAllBytes(file, File.ReadAllBytes(_repository.ObjectFile(other)));
        var directories = new StoredDirectories(new ObjectBatch(context, Token), damaged => damaged == id, id.Length, Token);

        await directories.ReadAsync([id, other]);

        NamesIn(directories, id).ShouldBeNull();
        NamesIn(directories, other).ShouldBe(["b.txt"]);
    }

    [Fact]
    public async Task ReadAsync_KnowsADirectoryWithAZeroBeforeItsMode()
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var inside = IdOf("a");
        _repository.WriteFile("tree", [.. Encoding.ASCII.GetBytes("040000 old\0"), .. Convert.FromHexString(inside)]);
        var id = _repository.Git("hash-object", "-t", "tree", "-w", "--literally", "tree");
        var directories = new StoredDirectories(new ObjectBatch(context, Token), _ => false, id.Length, Token);

        await directories.ReadAsync([id]);

        directories[id].ShouldHaveSingleItem().ShouldBe(new TreeItem(TreeItem.DirectoryMode, inside, "old"));
    }

    /// <summary>git cannot read them either.</summary>
    [Theory]
    [InlineData("xyz a\0")]
    [InlineData("100644 \0")]
    [InlineData(" a\0")]
    [InlineData("100644 a")]
    public async Task ReadAsync_TakesNoContentForADirectoryThatIsNone(string start)
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        _repository.WriteFile("tree", [.. Encoding.ASCII.GetBytes(start), .. Convert.FromHexString(IdOf("a"))]);
        var id = _repository.Git("hash-object", "-t", "tree", "-w", "--literally", "tree");
        var directories = new StoredDirectories(new ObjectBatch(context, Token), _ => false, id.Length, Token);

        await directories.ReadAsync([id, IdOf("b")]);

        directories[id].ShouldBeNull();
        NamesIn(directories, IdOf("b")).ShouldBe(["b.txt"]);
    }
}
