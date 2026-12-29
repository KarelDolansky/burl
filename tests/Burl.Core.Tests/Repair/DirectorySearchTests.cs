using System.Globalization;
using Burl.Core.Repair;

namespace Burl.Core.Tests.Repair;

public sealed class DirectorySearchTests
{
    private const int IdLength = 40;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static TreeItem File(string path, int content) => TreeItem.At(TreeItem.FileMode, content.ToString("x40", CultureInfo.InvariantCulture), path);

    private static string RootOf(IEnumerable<TreeItem> files) => IndexTrees.Of([.. files.OrderBy(file => file.Name, StringComparer.Ordinal)], IdLength)[^1].Id;

    [Fact]
    public void Find_TellsTheFilesOfTheCommitFromThoseThatCameLater()
    {
        var before = new[] { File("a.txt", 1), File("dir/b.txt", 2), File("dir/gone.txt", 3) };
        var commit = new[] { File("a.txt", 4), File("dir/b.txt", 2), File("new/deep/one.txt", 5), File("new/two.txt", 6) };
        var now = commit.Concat([File("later.txt", 7), File("new/deep/later.txt", 8), File("new/later.txt", 9)]);
        var root = RootOf(commit);

        var found = DirectorySearch.Find(before, now, id => id == root, [], IdLength, new SearchBudget(), Token);

        found.Select(directory => directory.Id).ShouldContain(root);
        found.Select(directory => directory.Id).ShouldBe(IndexTrees.Of(commit, IdLength).Select(tree => tree.Id), ignoreOrder: true);
    }

    [Fact]
    public void Find_TakesADamagedObjectForAFileThatHasChangedSince()
    {
        var commit = new[] { File("a.txt", 2), File("b.txt", 1) };
        var root = RootOf(commit);

        var found = DirectorySearch.Find([File("a.txt", 1), File("b.txt", 1)], [File("a.txt", 3), File("b.txt", 1)], id => id == root, [root, commit[0].ObjectId], IdLength, new SearchBudget(), Token);

        found.ShouldHaveSingleItem().Id.ShouldBe(root);
    }

    [Fact]
    public void Find_FindsACommitOfEverythingAlsoWhenAllChoicesAreTooMany()
    {
        var files = Enumerable.Range(0, 3000).Select(number => File($"dir{number % 40}/file{number}.txt", number)).ToList();
        var now = files.Select((file, number) => number % 2 == 0 ? File(file.Path, number + 5000) : file).ToList();
        var root = RootOf(now);

        DirectorySearch.Find(files, now, id => id == root, [], IdLength, new SearchBudget(), Token).ShouldContain(directory => directory.Id == root);
    }

    [Fact]
    public void Find_GivesUpWhenTheCommitHadAnotherContent()
    {
        var root = RootOf([File("a.txt", 2), File("b.txt", 9)]);

        DirectorySearch.Find([File("a.txt", 1), File("b.txt", 1)], [File("a.txt", 2), File("b.txt", 3)], id => id == root, [8.ToString("x40", CultureInfo.InvariantCulture)], IdLength, new SearchBudget(), Token).ShouldBeEmpty();
    }

    /// <summary>What git cannot read is not in the commit before, so only the id of the directory above tells that it is there.</summary>
    [Fact]
    public void Find_KeepsTheDirectoriesInWhichNothingHasChanged()
    {
        var kept = TreeItem.At(TreeItem.DirectoryMode, 7.ToString("x40", CultureInfo.InvariantCulture), "dir");
        var commit = new[] { File("a.txt", 2), kept };
        var root = RebuiltObject.Of(IndexTrees.Type, [.. commit.SelectMany(item => item.ToBytes())], IdLength, ObjectSource.WorkingTree).Id;

        var found = DirectorySearch.Find([File("a.txt", 1), kept, File("dir/b.txt", 3)], [File("a.txt", 2), File("dir/b.txt", 3)], id => id == root, [], IdLength, new SearchBudget(), Token);

        found.ShouldHaveSingleItem().Id.ShouldBe(root);
    }

    /// <summary>A directory that git cannot read, and that the commit has deleted.</summary>
    [Fact]
    public void Find_SeesThatADirectoryThatCannotBeReadHasGone()
    {
        var gone = TreeItem.At(TreeItem.DirectoryMode, 7.ToString("x40", CultureInfo.InvariantCulture), "dir/gone");
        var above = TreeItem.At(TreeItem.DirectoryMode, 8.ToString("x40", CultureInfo.InvariantCulture), "dir");
        var commit = new[] { File("a.txt", 1), File("dir/b.txt", 2) };
        var root = RootOf(commit);

        var found = DirectorySearch.Find([File("a.txt", 1), above, File("dir/b.txt", 2), gone], commit, id => id == root, [], IdLength, new SearchBudget(), Token);

        found.Select(directory => directory.Id).ShouldBe(IndexTrees.Of(commit, IdLength).Select(tree => tree.Id), ignoreOrder: true);
    }

    [Fact]
    public void Find_SharesTheWorkWithTheSearchesAfterIt()
    {
        var before = Enumerable.Range(0, 200).Select(number => File($"{number:000}.txt", number)).ToList();
        var now = before.Select((file, number) => number % 20 == 0 ? File(file.Path, number + 5000) : file).ToList();
        var commit = before.Select((file, number) => number % 40 == 0 ? File(file.Path, number + 5000) : file).ToList();
        var root = RootOf(commit);
        var budget = new SearchBudget(1_200_000);

        DirectorySearch.Find(before, now, id => id == root, [], IdLength, budget, Token).ShouldHaveSingleItem().Id.ShouldBe(root);
        DirectorySearch.Find(before, now, id => id == root, [], IdLength, budget, Token).ShouldBeEmpty();

        budget.TryTake(1).ShouldBeTrue();
    }

    /// <summary>As when no commit before can be read: then every file may be new.</summary>
    [Fact]
    public void Find_CountsTheChoicesOfSmallDirectoriesToo()
    {
        var now = Enumerable.Range(0, 4000).Select(number => File($"{number % 400}/{number}.txt", number)).ToList();
        var tried = 0;

        DirectorySearch.Find([], now, _ => { tried++; return false; }, [], IdLength, new SearchBudget(1_000_000), Token).ShouldBeEmpty();

        tried.ShouldBeLessThan(20_000);
    }

    [Fact]
    public async Task Find_StopsWhenItIsNoLongerWanted()
    {
        using var source = new CancellationTokenSource();
        await source.CancelAsync();

        Should.Throw<OperationCanceledException>(() => DirectorySearch.Find([], [File("a.txt", 1)], _ => false, [], IdLength, new SearchBudget(), source.Token));
    }
}
