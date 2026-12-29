using System.Globalization;
using Burl.Core.Git;
using Burl.Core.Repair;
using Burl.Core.Repositories;
using Burl.Core.Tests.Infrastructure;
using Burl.Core.Trust;
using Burl.Core.Writing;
using Burl.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Burl.Core.Tests.Repair;

/// <summary>
/// Each test damages a repository as a power failure can. What a repair brings back must be what was there, bit by bit, and the
/// files of the working tree must stay as they are.
/// </summary>
public sealed class RepairServiceTests : IDisposable
{
    private readonly TestRepository _repository = TestRepository.Create();
    private readonly TestRepairs _repairs = new();
    private readonly DirectoryInfo _outside = Directory.CreateTempSubdirectory("burl-repair-");

    public RepairServiceTests()
    {
        _repository.Git("config", "user.name", "Alice Example");
        _repository.Git("config", "user.email", "alice@example.com");
        _repository.Git("config", "core.logAllRefUpdates", "true");
        _repository.WriteFile("a.txt", "first\n").WriteFile("dir/b.txt", "b\n").WriteFile("dir/sub/c.txt", "c\n").Commit("First");
        _repository.WriteFile("a.txt", "second\n").WriteFile("dir/sub/c.txt", "changed\n").Commit("Second");
    }

    public void Dispose()
    {
        TestDirectory.Delete(_outside.FullName);
        _repairs.Dispose();
        _repository.Dispose();
    }

    public static TheoryData<string, ObjectDamage> BrokenObjects
    {
        get
        {
            var data = new TheoryData<string, ObjectDamage>();
            foreach (var revision in new[] { "HEAD:a.txt", "HEAD:dir/sub/c.txt", "HEAD:dir", "HEAD^{tree}", "HEAD", "HEAD~1" })
            {
                foreach (var damage in Enum.GetValues<ObjectDamage>())
                {
                    data.Add(revision, damage);
                }
            }

            return data;
        }
    }

    public static TheoryData<ObjectDamage> IndexDamage => [ObjectDamage.Empty, ObjectDamage.Zeros, ObjectDamage.Half, ObjectDamage.HalfZeros];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Index => Path.Combine(_repository.GitDirectory, "index");

    private Task<RepositoryContext> OpenAsync() => Infrastructure.Repositories.OpenAsync(_repository.Path);

    /// <summary>In a reftable repository git does not show the entry of a commit that it cannot read.</summary>
    private void SkipWithoutLogFiles() => Assert.SkipUnless(_repository.HasRefFiles, "The reflogs are not in files.");

    private string IdOf(string revision) => _repository.Git("rev-parse", revision);

    private string Files() =>
        string.Join('\n', Directory.EnumerateFiles(_repository.Path, "*", SearchOption.AllDirectories)
            .Where(file => !file.StartsWith(_repository.GitDirectory, StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .Select(file => $"{file} {new FileInfo(file).LastWriteTimeUtc.Ticks} {Convert.ToHexString(File.ReadAllBytes(file))}"));

    /// <summary>What git says about the whole repository, and all contents of the last commits.</summary>
    private string State() => string.Join(
        '\n',
        _repository.Git("fsck", "--full", "--no-dangling", "--no-progress"),
        _repository.Git("log", "--all", "--format=raw", "--raw", "--no-abbrev", "--patch"),
        _repository.Git("ls-files", "--stage"),
        _repository.Git("status", "--porcelain=v2", "--branch"));

    private static async Task<RepairResult> RepairAsync(RepairService repairs, RepositoryContext context)
    {
        var plan = await RepairService.InspectAsync(context, Token);
        return await repairs.RepairAsync(context, RequestOf(plan), Token);
    }

    private Task<RepairResult> RepairAsync(RepositoryContext context) => RepairAsync(_repairs.Service, context);

    private static RepairRequest RequestOf(RepairPlan plan) => new(plan.Index == IndexCondition.Repairable, [.. plan.Objects.Select(found => found.Id)]);

    [Fact]
    public async Task Inspect_FindsNothingInAWholeRepository()
    {
        await using var context = await OpenAsync();

        var plan = await RepairService.InspectAsync(context, Token);

        plan.Index.ShouldBe(IndexCondition.Whole);
        plan.Objects.ShouldBeEmpty();
        var result = await _repairs.Service.RepairAsync(context, new RepairRequest(Index: false, []), Token);
        result.Id.ShouldBeNull();
        _repairs.Count.ShouldBe(0);
    }

    [Theory]
    [MemberData(nameof(BrokenObjects))]
    public async Task Repair_BringsAnObjectBackAsItWas(string revision, ObjectDamage damage)
    {
        if (!revision.Contains(':') && !revision.Contains('^'))
        {
            SkipWithoutLogFiles();
        }

        var id = IdOf(revision);
        var (state, files) = (State(), Files());
        await using var context = await OpenAsync();
        _repository.DamageObject(id, damage);

        var plan = await RepairService.InspectAsync(context, Token);
        var result = await RepairAsync(context);

        var broken = plan.Objects.ShouldHaveSingleItem();
        broken.Id.ShouldBe(id);
        broken.IsMissing.ShouldBe(damage == ObjectDamage.Deleted);
        (broken.Kind, broken.Path, broken.Subject).ShouldBe(revision switch
        {
            "HEAD" => (BrokenObjectKind.Commit, null, "Second"),
            "HEAD~1" => (BrokenObjectKind.Commit, null, "First"),
            "HEAD^{tree}" => (BrokenObjectKind.Directory, string.Empty, null),
            "HEAD:dir" => (BrokenObjectKind.Directory, "dir", null),
            _ => (BrokenObjectKind.File, revision["HEAD:".Length..], null),
        });
        broken.Source.ShouldBe((damage, broken.Kind) switch
        {
            (ObjectDamage.Longer or ObjectDamage.Shorter, _) => ObjectSource.DamagedFile,
            (_, BrokenObjectKind.Commit) => ObjectSource.Reflog,
            (_, BrokenObjectKind.Directory) => ObjectSource.Index,
            _ => ObjectSource.WorkingTree,
        });
        result.Problem.ShouldBeNull();
        result.Restored.ShouldBe([broken]);
        result.Lost.ShouldBeEmpty();
        result.Left.Objects.ShouldBeEmpty();
        State().ShouldBe(state);
        Files().ShouldBe(files);
        _repairs.Count.ShouldBe(damage == ObjectDamage.Deleted ? 0 : 1);
    }

    [Fact]
    public async Task Repair_BringsEverythingOfTheLastCommitBack()
    {
        SkipWithoutLogFiles();
        var ids = new[] { "HEAD", "HEAD^{tree}", "HEAD:dir", "HEAD:dir/sub", "HEAD:a.txt", "HEAD:dir/sub/c.txt" }.Select(IdOf).ToList();
        var (state, files) = (State(), Files());
        await using var context = await OpenAsync();
        ids.ForEach(id => _repository.DamageObject(id, ObjectDamage.Empty));

        var result = await RepairAsync(context);

        result.Restored.Select(found => found.Id).ShouldBe(ids, ignoreOrder: true);
        result.Restored.Select(found => found.Kind).ShouldBe([.. Enumerable.Repeat(BrokenObjectKind.File, 2), .. Enumerable.Repeat(BrokenObjectKind.Directory, 3), BrokenObjectKind.Commit]);
        State().ShouldBe(state);
        Files().ShouldBe(files);
    }

    [Theory]
    [MemberData(nameof(IndexDamage))]
    public async Task Repair_WritesTheIndexFromTheLastCommit(ObjectDamage damage)
    {
        var state = State();
        _repository.WriteFile("new.txt", "new\n");
        _repository.Git("add", "new.txt");
        _repository.WriteFile("a.txt", "mine\n");
        var files = Files();
        await using var context = await OpenAsync();
        TestRepository.DamageFile(Index, damage);
        var damaged = await File.ReadAllBytesAsync(Index, Token);

        var plan = await RepairService.InspectAsync(context, Token);
        var result = await RepairAsync(context);

        plan.Index.ShouldBe(IndexCondition.Repairable);
        result.IsIndexRepaired.ShouldBeTrue();
        result.Left.Index.ShouldBe(IndexCondition.Whole);
        Files().ShouldBe(files);
        _repository.Git("status", "--porcelain").ShouldBe(" M a.txt\n?? new.txt");
        _repairs.Copies().ShouldHaveSingleItem().ShouldBe(damaged);
        _repository.DeleteFile("new.txt").WriteFile("a.txt", "second\n");
        State().ShouldBe(state);
    }

    [Theory]
    [MemberData(nameof(IndexDamage))]
    public async Task Undo_BringsTheDamagedIndexBack(ObjectDamage damage)
    {
        await using var context = await OpenAsync();
        TestRepository.DamageFile(Index, damage);
        var damaged = await File.ReadAllBytesAsync(Index, Token);
        var result = await RepairAsync(context);
        (await File.ReadAllBytesAsync(Index, Token)).ShouldNotBe(damaged);

        await _repairs.Service.UndoAsync(context, result.Id!, Token);

        (await File.ReadAllBytesAsync(Index, Token)).ShouldBe(damaged);
        File.Exists(Index + ".lock").ShouldBeFalse();
    }

    [Fact]
    public async Task Undo_LeavesAnIndexThatChangedSince()
    {
        await using var context = await OpenAsync();
        TestRepository.DamageFile(Index, ObjectDamage.Empty);
        var result = await RepairAsync(context);
        _repository.WriteFile("new.txt", "new\n");
        _repository.Git("add", "new.txt");
        var staged = await File.ReadAllBytesAsync(Index, Token);

        await Should.ThrowAsync<RepairUndoConflictException>(() => _repairs.Service.UndoAsync(context, result.Id!, Token));

        (await File.ReadAllBytesAsync(Index, Token)).ShouldBe(staged);
    }

    /// <summary>The repair looks at everything again after it has written the index, and another program can use it by then.</summary>
    [Fact]
    public async Task Undo_LeavesAnIndexThatChangedRightAfterTheRepair()
    {
        var isStaged = false;
        TestRepository.DamageFile(Index, ObjectDamage.Zeros);
        using var runner = new ObservedGitRunner(Runners.Create()) { Meanwhile = AfterCommand };
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path, runner);
        var plan = await RepairService.InspectAsync(context, Token);
        _repository.WriteFile("staged.txt", "staged\n");
        var repairs = _repairs.Create(Writers.CreateTrusting(runner: runner));

        var result = await repairs.RepairAsync(context, RequestOf(plan), Token);
        result.IsIndexRepaired.ShouldBeTrue();
        isStaged.ShouldBeTrue();
        await Should.ThrowAsync<RepairUndoConflictException>(() => repairs.UndoAsync(context, result.Id!, Token));

        _repository.Git("status", "--porcelain").ShouldBe("A  staged.txt");

        void AfterCommand(GitRequest request)
        {
            if (!isStaged && File.ReadAllBytes(Index)[0] == 'D')
            {
                isStaged = true;
                _repository.Git("add", "staged.txt");
            }
        }
    }

    /// <summary>The names of a split index are in a second file, which belongs to the one that is prepared aside.</summary>
    [Theory]
    [InlineData("core.splitIndex", "true")]
    [InlineData("core.untrackedCache", "true")]
    [InlineData("index.version", "4")]
    public async Task Repair_WritesTheIndexWithTheSettingsOfTheRepository(string key, string value)
    {
        _repository.Git("config", key, value);
        var staged = _repository.Git("ls-files", "--stage");
        await using var context = await OpenAsync();
        TestRepository.DamageFile(Index, ObjectDamage.Half);

        (await RepairAsync(context)).IsIndexRepaired.ShouldBeTrue();

        _repository.Git("ls-files", "--stage").ShouldBe(staged);
        _repository.Git("status", "--porcelain").ShouldBeEmpty();
        _repository.Git("ls-files", "--debug", "a.txt").ShouldContain("size: 7");
    }

    /// <summary>A program that holds the file prepared aside must not hide what the repair has done.</summary>
    [Fact]
    public async Task Repair_TellsWhatItDidWhenTheFileAsideStays()
    {
        await using var context = await OpenAsync();
        _repository.DamageObject(IdOf("HEAD:a.txt"), ObjectDamage.Empty);
        TestRepository.DamageFile(Index, ObjectDamage.Empty);
        using var runner = new ObservedGitRunner(Runners.Create()) { Meanwhile = AfterCommand };
        var plan = await RepairService.InspectAsync(context, Token);

        var result = await _repairs.Create(Writers.CreateTrusting(runner: runner)).RepairAsync(context, RequestOf(plan), Token);

        result.Restored.ShouldHaveSingleItem();
        result.IsIndexRepaired.ShouldBeFalse();
        result.Problem.ShouldNotBeNullOrWhiteSpace();

        void AfterCommand(GitRequest request)
        {
            if (request.Subcommand == "read-tree")
            {
                var aside = IndexesAside().ShouldHaveSingleItem();
                File.Delete(aside);
                Directory.CreateDirectory(aside);
            }
        }
    }

    /// <summary>A computer that stops in the middle of a repair leaves the file aside, and maybe git's lock of it.</summary>
    [Fact]
    public async Task Repair_DeletesTheOldFilesAsideOfInterruptedOnes()
    {
        await using var context = await OpenAsync();
        TestRepository.DamageFile(Index, ObjectDamage.Empty);
        var (old, recent) = ($"burl-index-{Guid.NewGuid():N}", $"burl-index-{Guid.NewGuid():N}");
        foreach (var (name, age) in new[] { (old, 2), (old + ".lock", 2), (recent, 0), ("burl-index-notes.txt", 2) })
        {
            var file = Path.Combine(_repository.GitDirectory, name);
            await File.WriteAllTextAsync(file, "left", Token);
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow - TimeSpan.FromDays(age));
        }

        var result = await RepairAsync(context);

        (result.IsIndexRepaired, result.Problem).ShouldBe((true, null));
        IndexesAside().Select(Path.GetFileName).ShouldBe([recent, "burl-index-notes.txt"], ignoreOrder: true);
    }

    [Fact]
    public async Task Undo_DoesNotTouchAnotherRepository()
    {
        await using var context = await OpenAsync();
        TestRepository.DamageFile(Index, ObjectDamage.Empty);
        var result = await RepairAsync(context);
        using var copy = _repository.Copy();
        await using var other = await Infrastructure.Repositories.OpenAsync(copy.Path);

        await Should.ThrowAsync<RepairNotFoundException>(() => _repairs.Service.UndoAsync(other, result.Id!, Token));
        await Should.ThrowAsync<RepairNotFoundException>(() => _repairs.Service.UndoAsync(context, "../" + result.Id, Token));
    }

    [Fact]
    public async Task Repair_WritesAnEmptyIndexBeforeTheFirstCommit()
    {
        using var repository = TestRepository.Create();
        repository.WriteFile("a.txt", "a\n");
        repository.Git("add", "a.txt");
        await using var context = await Infrastructure.Repositories.OpenAsync(repository.Path);
        TestRepository.DamageFile(Path.Combine(repository.GitDirectory, "index"), ObjectDamage.Zeros);

        var result = await RepairAsync(context);

        result.IsIndexRepaired.ShouldBeTrue();
        repository.Git("status", "--porcelain").ShouldBe("?? a.txt");
    }

    [Theory]
    [InlineData("everything")]
    [InlineData("a part")]
    [InlineData("a renamed file")]
    [InlineData("a deleted directory")]
    [InlineData("two commits")]
    [InlineData("an amended commit")]
    [InlineData("an amended message")]
    [InlineData("a program")]
    [InlineData("a link")]
    [InlineData("the first commit")]
    public async Task Repair_BringsBackWhatTheLastCommitHasWritten(string commit)
    {
        SkipWithoutLogFiles();
        var stored = StoredObjects();
        Commit(commit);
        var lost = StoredObjects().Except(stored).ToList();
        lost.Count.ShouldBeGreaterThan(1);
        await using var context = await OpenAsync();
        var (state, files) = (State(), Files());
        lost.ForEach(id => _repository.DamageObject(id, ObjectDamage.Empty));
        TestRepository.DamageFile(Index, ObjectDamage.Zeros);

        var result = await RepairAsync(context);

        result.Lost.ShouldBeEmpty();
        result.IsIndexRepaired.ShouldBeTrue();
        State().ShouldBe(state);
        Files().ShouldBe(files);
    }

    [Theory]
    [InlineData]
    [InlineData("--amend")]
    public async Task Repair_BringsACommitWithoutChangesBack(params string[] options)
    {
        SkipWithoutLogFiles();
        _repository.Git(["commit", "--quiet", "--allow-empty", "--message", "Third\n\nBody", .. options]);
        await using var context = await OpenAsync();
        var state = State();
        _repository.DamageObject(IdOf("HEAD"), ObjectDamage.Empty);
        TestRepository.DamageFile(Index, ObjectDamage.Empty);

        (await RepairAsync(context)).Restored.ShouldHaveSingleItem().Subject.ShouldBe("Third");

        State().ShouldBe(state);
    }

    [Fact]
    public async Task Repair_BringsTheLastCommitBackAlsoWhenAFileHasChangedSince()
    {
        SkipWithoutLogFiles();
        var stored = StoredObjects();
        _repository.WriteFile("dir/sub/c.txt", "third\n").WriteFile("a.txt", "third too\n").Commit("Third");
        var (lost, head, changed) = (StoredObjects().Except(stored).ToList(), IdOf("HEAD^{tree}"), IdOf("HEAD:a.txt"));
        _repository.WriteFile("a.txt", "changed since\n");
        await using var context = await OpenAsync();
        var status = _repository.Git("status", "--porcelain=v2");
        lost.ForEach(id => _repository.DamageObject(id, ObjectDamage.Zeros));
        TestRepository.DamageFile(Index, ObjectDamage.Empty);

        var result = await RepairAsync(context);

        var left = result.Lost.ShouldHaveSingleItem();
        (left.Id, left.Path).ShouldBe((changed, "a.txt"));
        result.IsIndexRepaired.ShouldBeTrue();
        IdOf("HEAD^{tree}").ShouldBe(head);
        _repository.Git("status", "--porcelain=v2").ShouldBe(status);
    }

    [Fact]
    public async Task Repair_BringsTheLastCommitBackAlsoWhenFilesWereAddedSince()
    {
        SkipWithoutLogFiles();
        var stored = StoredObjects();
        _repository.WriteFile("new/one.txt", "one\n").WriteFile("new/deep/two.txt", "two\n").WriteFile("a.txt", "third\n").Commit("Third");
        var (lost, head) = (StoredObjects().Except(stored).ToList(), IdOf("HEAD^{tree}"));
        _repository.WriteFile("new/later.txt", "later\n").WriteFile("new/deep/later.txt", "later\n").WriteFile("dir/later.txt", "later\n");
        await using var context = await OpenAsync();
        var status = _repository.Git("status", "--porcelain=v2");
        lost.ForEach(id => _repository.DamageObject(id, ObjectDamage.Deleted));
        TestRepository.DamageFile(Index, ObjectDamage.Empty);

        var result = await RepairAsync(context);

        result.Lost.ShouldBeEmpty();
        result.Left.Objects.ShouldBeEmpty();
        IdOf("HEAD^{tree}").ShouldBe(head);
        _repository.Git("status", "--porcelain=v2").ShouldBe(status);
        _repository.Git("fsck", "--strict").ShouldBeEmpty();
    }

    [Fact]
    public async Task Repair_DoesNotMakeUpTheSignatureOfACommit()
    {
        SkipWithoutLogFiles();
        var content = _repository.Git("cat-file", "commit", "HEAD").Replace("\n\n", "\ngpgsig -----BEGIN SSH SIGNATURE-----\n AAAA\n -----END SSH SIGNATURE-----\n\n", StringComparison.Ordinal);
        var file = Path.Combine(_outside.FullName, "commit");
        await File.WriteAllTextAsync(file, content + '\n', Token);
        var id = _repository.Git("hash-object", "-t", "commit", "-w", "--no-filters", file);
        _repository.Git("update-ref", "-m", "commit: Second", "HEAD", id);
        await using var context = await OpenAsync();
        _repository.DamageObject(id, ObjectDamage.Empty);

        var result = await RepairAsync(context);

        result.Restored.ShouldBeEmpty();
        var lost = result.Lost.ShouldHaveSingleItem();
        (lost.Id, lost.Subject, lost.Source).ShouldBe((id, "Second", ObjectSource.None));
    }

    private void Commit(string kind)
    {
        switch (kind)
        {
            case "everything":
                _repository.WriteFile("a.txt", "third\n").WriteFile("new/deep/d.txt", "d\n").DeleteFile("dir/b.txt").Commit("Third");
                break;
            case "a part":
                _repository.WriteFile(".gitignore", "ignored/\n").Commit("Ignore");
                _repository.WriteFile("a.txt", "not staged\n").WriteFile("dir/sub/c.txt", "third\n").WriteFile("dir/new.txt", "new\n").WriteFile("untracked.txt", "u\n").WriteFile("ignored/i.txt", "i\n");
                _repository.Git("add", "dir");
                _repository.Git("commit", "--quiet", "--message", "Third");
                break;
            case "a renamed file":
                _repository.Git("mv", "dir/sub/c.txt", "moved.txt");
                _repository.Git("commit", "--quiet", "--message", "Third");
                break;
            case "a deleted directory":
                _repository.DeleteFile("dir/b.txt").DeleteFile("dir/sub/c.txt").Commit("Third");
                break;
            case "two commits":
                _repository.WriteFile("dir/sub/c.txt", "third\n").Commit("Third");
                _repository.WriteFile("dir/b.txt", "fourth\n").WriteFile("dir/d.txt", "d\n").Commit("Fourth");
                break;
            case "an amended commit":
                _repository.WriteFile("dir/b.txt", "third\n");
                _repository.Git("commit", "--quiet", "--all", "--amend", "--message", "Amended");
                break;
            case "an amended message":
                _repository.WriteFile("dir/b.txt", "third\n").Commit("Third");
                _repository.Git("commit", "--quiet", "--amend", "--message", "Amended");
                break;
            case "a program":
                if (OperatingSystem.IsWindows())
                {
                    Assert.Skip("Windows does not tell which files are programs.");
                }
                else
                {
                    File.SetUnixFileMode(_repository.FullPath("dir/b.txt"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                }

                _repository.WriteFile("a.txt", "third\n").Commit("Third");
                break;
            case "a link":
                Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows needs a permission for links.");
                File.CreateSymbolicLink(_repository.FullPath("dir/link"), "b.txt");
                _repository.Commit("Third");
                break;
            case "the first commit":
                _repository.Git("switch", "--quiet", "--orphan", "empty");
                _repository.WriteFile("one.txt", "1\n").WriteFile("two/two.txt", "2\n").Commit("Other");
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(kind), kind, null);
        }
    }

    private HashSet<string> StoredObjects() =>
        [.. _repository.Git("cat-file", "--batch-all-objects", "--batch-check=%(objectname)").Split('\n').Where(id => File.Exists(_repository.ObjectFile(id)))];

    [Fact]
    public async Task Repair_LeavesTheIndexOfAMergeWithItsConflicts()
    {
        _repository.Git("switch", "--quiet", "--create", "topic", "HEAD~1");
        _repository.WriteFile("a.txt", "topic\n").Commit("Topic");
        _repository.TryGit("merge", "main").ExitCode.ShouldBe(1);
        await using var context = await OpenAsync();
        TestRepository.DamageFile(Index, ObjectDamage.Empty);

        var result = await RepairAsync(context);

        result.IsIndexRepaired.ShouldBeFalse();
        result.Left.Index.ShouldBe(IndexCondition.OperationInProgress);
        new FileInfo(Index).Length.ShouldBe(0);
    }

    [Fact]
    public async Task Repair_LeavesTheIndexOfASparseCheckout()
    {
        _repository.Git("sparse-checkout", "set", "dir");
        await using var context = await OpenAsync();
        TestRepository.DamageFile(Index, ObjectDamage.Empty);

        var result = await RepairAsync(context);

        result.Left.Index.ShouldBe(IndexCondition.SparseCheckout);
        new FileInfo(Index).Length.ShouldBe(0);
    }

    [Fact]
    public async Task Repair_LeavesTheIndexWhenTheLastCommitIsNotWhole()
    {
        await using var context = await OpenAsync();
        TestRepository.DamageFile(Index, ObjectDamage.Empty);
        _repository.DamageObject(IdOf("HEAD:dir"), ObjectDamage.Empty);
        _repository.DeleteFile("dir/b.txt").WriteFile("dir/sub/c.txt", "changed since\n");
        var files = Files();

        var result = await RepairAsync(context);

        result.Left.Index.ShouldBe(IndexCondition.HeadUnreadable);
        result.Lost.ShouldHaveSingleItem().Path.ShouldBe("dir");
        new FileInfo(Index).Length.ShouldBe(0);
        Files().ShouldBe(files);
    }

    [Fact]
    public async Task Repair_TakesNoContentThatIsNotTheSame()
    {
        var id = IdOf("HEAD:a.txt");
        _repository.WriteFile("a.txt", "changed since\n");
        await using var context = await OpenAsync();
        _repository.DamageObject(id, ObjectDamage.Half);
        var damaged = await File.ReadAllBytesAsync(_repository.ObjectFile(id), Token);

        var result = await RepairAsync(context);

        var lost = result.Lost.ShouldHaveSingleItem();
        (lost.Id, lost.Path, lost.Source).ShouldBe((id, "a.txt", ObjectSource.None));
        result.Restored.ShouldBeEmpty();
        result.Left.Objects.ShouldHaveSingleItem().IsMissing.ShouldBeTrue();
        File.Exists(_repository.ObjectFile(id)).ShouldBeFalse();
        _repairs.Copies().ShouldHaveSingleItem().ShouldBe(damaged);
        (await File.ReadAllTextAsync(_repository.FullPath("a.txt"), Token)).ShouldBe("changed since\n");
    }

    [Fact]
    public async Task Repair_FindsTheContentInAnotherFileWithTheSame()
    {
        _repository.WriteFile("copy.txt", "second\n").Commit("Copy");
        var id = IdOf("HEAD:a.txt");
        _repository.WriteFile("a.txt", "changed since\n");
        await using var context = await OpenAsync();
        _repository.DamageObject(id, ObjectDamage.Empty);

        var result = await RepairAsync(context);

        result.Restored.ShouldHaveSingleItem().Path.ShouldBe("copy.txt");
        _repository.Git("cat-file", "-p", id).ShouldBe("second");
    }

    [Fact]
    public async Task Repair_TakesAnUnknownObjectAway()
    {
        _repository.WriteFile("other.txt", "other\n");
        var id = _repository.Git("hash-object", "-w", "other.txt");
        _repository.DeleteFile("other.txt");
        var state = State();
        await using var context = await OpenAsync();
        _repository.DamageObject(id, ObjectDamage.Zeros);

        var result = await RepairAsync(context);

        result.Lost.ShouldHaveSingleItem().Kind.ShouldBe(BrokenObjectKind.Unknown);
        result.Left.Objects.ShouldBeEmpty();
        State().ShouldBe(state);
    }

    [Fact]
    public async Task Repair_UncoversTheCopyInAPack()
    {
        var id = IdOf("HEAD:a.txt");
        var loose = await File.ReadAllBytesAsync(_repository.ObjectFile(id), Token);
        _repository.Git("repack", "-a", "-d", "--quiet");
        _repository.WriteFile("a.txt", "changed since\n");
        var state = State();
        Directory.CreateDirectory(Path.GetDirectoryName(_repository.ObjectFile(id))!);
        await File.WriteAllBytesAsync(_repository.ObjectFile(id), loose[..5], Token);
        await using var context = await OpenAsync();

        var result = await RepairAsync(context);

        result.Restored.ShouldHaveSingleItem().Source.ShouldBe(ObjectSource.Repository);
        File.Exists(_repository.ObjectFile(id)).ShouldBeFalse();
        State().ShouldBe(state);
    }

    [Theory]
    [InlineData("* text=auto eol=crlf\n", "line\r\nline\r\n")]
    [InlineData("* -text\n", "line\r\nline\r\n")]
    [InlineData("*.txt ident\n", "$Id$\n")]
    public async Task Repair_ConvertsAFileAsGitDoes(string attributes, string content)
    {
        _repository.WriteFile(".gitattributes", attributes).WriteFile("text.txt", content).Commit("Text");
        _repository.DeleteFile("text.txt");
        _repository.Git("checkout", "--quiet", "--", "text.txt");
        var id = IdOf("HEAD:text.txt");
        var state = State();
        await using var context = await OpenAsync();
        _repository.DamageObject(id, ObjectDamage.Empty);

        (await RepairAsync(context)).Restored.ShouldHaveSingleItem().Id.ShouldBe(id);

        State().ShouldBe(state);
    }

    [Fact]
    public async Task Repair_TakesAFileAsItIsWhenGitWouldConvertItNow()
    {
        _repository.WriteFile("windows.txt", "line\r\n").Commit("Text");
        var id = IdOf("HEAD:windows.txt");
        _repository.WriteFile(".gitattributes", "* text=auto\n");
        await using var context = await OpenAsync();
        _repository.DamageObject(id, ObjectDamage.Empty);

        (await RepairAsync(context)).Restored.ShouldHaveSingleItem().Id.ShouldBe(id);

        _repository.Git("cat-file", "-s", id).ShouldBe("6");
    }

    [Fact]
    public async Task Repair_RunsTheFiltersOfTheRepository()
    {
        _repository.Git("config", "filter.upper.clean", "tr a-z A-Z");
        _repository.Git("config", "filter.upper.smudge", "tr A-Z a-z");
        _repository.WriteFile(".gitattributes", "*.up filter=upper\n").WriteFile("text.up", "text\n").Commit("Filtered");
        var id = IdOf("HEAD:text.up");
        var store = Substitute.For<IRepositoryTrustStore>();
        store.IsTrustedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(true);
        await using var context = await Infrastructure.Repositories.CreateOpener(store).OpenAsync(_repository.Path, Token);
        _repository.DamageObject(id, ObjectDamage.Empty);

        (await RepairAsync(context)).Restored.ShouldHaveSingleItem().Id.ShouldBe(id);

        _repository.Git("cat-file", "-p", id).ShouldBe("TEXT");
    }

    [Theory]
    [InlineData("náměstí ☂.txt")]
    [InlineData("'single' and space.txt")]
    [InlineData("-w")]
    [InlineData("\"quoted\".txt")]
    [InlineData("back\\slash.txt")]
    [InlineData("\"both\\ways\"\t.txt")]
    public async Task Repair_TakesAnyNameOfAFile(string name)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows() && name.IndexOfAny(['"', '\\']) >= 0, "Windows has no such names.");
        _repository.WriteFile(name, "content\n").Commit("Name");
        var ids = new[] { "HEAD^{tree}", $"HEAD:{name}" }.Select(IdOf).ToList();
        var state = State();
        await using var context = await OpenAsync();
        ids.ForEach(id => _repository.DamageObject(id, ObjectDamage.Empty));

        (await RepairAsync(context)).Restored.Select(found => found.Path).ShouldBe([name, string.Empty]);

        State().ShouldBe(state);
    }

    [Fact]
    public async Task Repair_BringsALinkBack()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows lets not everyone create links.");
        File.CreateSymbolicLink(_repository.FullPath("link"), "dir/b.txt");
        _repository.Commit("Link");
        var id = IdOf("HEAD:link");
        var state = State();
        await using var context = await OpenAsync();
        _repository.DamageObject(id, ObjectDamage.Zeros);

        (await RepairAsync(context)).Restored.ShouldHaveSingleItem().Path.ShouldBe("link");

        State().ShouldBe(state);
    }

    [Theory]
    [InlineData("--allow-empty", "--message=Subject", "--message=Body\n\n\nand more\n#1 is no comment")]
    [InlineData("--amend", "--message=Amended")]
    [InlineData("--amend", "--cleanup=whitespace", "--message=# is no comment\n\n# here")]
    [InlineData("--allow-empty", "--cleanup=verbatim", "--message=\n\nSpaces  \n\n\n")]
    [InlineData("--allow-empty", "--message=Příliš žluťoučký kůň")]
    public async Task Repair_MakesACommitAgain(params string[] options)
    {
        SkipWithoutLogFiles();
        _repository.Git(["commit", "--quiet", .. options]);
        var id = IdOf("HEAD");
        var state = State();
        await using var context = await OpenAsync();
        _repository.DamageObject(id, ObjectDamage.Empty);

        (await RepairAsync(context)).Restored.ShouldHaveSingleItem().Kind.ShouldBe(BrokenObjectKind.Commit);

        State().ShouldBe(state);
    }

    [Fact]
    public async Task Repair_MakesTheFirstCommitAgain()
    {
        SkipWithoutLogFiles();
        using var repository = TestRepository.Create();
        repository.Git("config", "user.name", "Alice Example");
        repository.Git("config", "user.email", "alice@example.com");
        repository.WriteFile("a.txt", "a\n");
        repository.Git("add", "a.txt");
        repository.Git("commit", "--quiet", "--message", "First");
        var id = repository.Git("rev-parse", "HEAD");
        await using var context = await Infrastructure.Repositories.OpenAsync(repository.Path);
        repository.DamageObject(id, ObjectDamage.Empty);

        (await RepairAsync(context)).Restored.ShouldHaveSingleItem().Id.ShouldBe(id);

        repository.Git("fsck", "--full").ShouldBeEmpty();
    }

    [Fact]
    public async Task Repair_BringsTheCommitsOfOtherBranchesBack()
    {
        SkipWithoutLogFiles();
        var before = State();
        _repository.Git("switch", "--quiet", "--create", "topic");
        _repository.Git("commit", "--quiet", "--allow-empty", "--message", "One");
        _repository.Git("commit", "--quiet", "--allow-empty", "--message", "Two");
        string[] ids = [IdOf("topic"), IdOf("topic~1")];
        _repository.Git("switch", "--quiet", "main");
        var state = State();
        state.ShouldNotBe(before);
        await using var context = await OpenAsync();
        _repository.DamageObject(ids[0], ObjectDamage.Empty);
        _repository.DamageObject(ids[1], ObjectDamage.Deleted);

        (await RepairAsync(context)).Restored.Select(found => found.Id).ShouldBe(ids, ignoreOrder: true);

        State().ShouldBe(state);
    }

    [Fact]
    public async Task Repair_DoesNotMakeUpACommitThatNothingDescribes()
    {
        SkipWithoutLogFiles();
        _repository.Git("commit", "--quiet", "--allow-empty", "--message", "One");
        var id = IdOf("HEAD");
        Directory.Delete(Path.Combine(_repository.GitDirectory, "logs"), recursive: true);
        await using var context = await OpenAsync();
        _repository.DamageObject(id, ObjectDamage.Half);

        var result = await RepairAsync(context);

        var lost = result.Lost.ShouldHaveSingleItem();
        (lost.Kind, lost.Subject, lost.Source).ShouldBe((BrokenObjectKind.Commit, null, ObjectSource.None));
        IdOf("HEAD").ShouldBe(id);
        await Should.ThrowAsync<HeadUnreadableException>(() => StatusService.GetStatusAsync(context, Token));
    }

    [Fact]
    public async Task Repair_ChangesNothingWhenMoreIsDamagedThanTheUserSaw()
    {
        await using var context = await OpenAsync();
        _repository.DamageObject(IdOf("HEAD:a.txt"), ObjectDamage.Empty);
        var plan = await RepairService.InspectAsync(context, Token);
        _repository.DamageObject(IdOf("HEAD:dir"), ObjectDamage.Empty);

        await Should.ThrowAsync<RepairOutdatedException>(() => _repairs.Service.RepairAsync(context, RequestOf(plan), Token));

        new FileInfo(_repository.ObjectFile(plan.Objects[0].Id)).Length.ShouldBe(0);
        _repairs.Count.ShouldBe(0);
    }

    [Fact]
    public async Task Repair_NeedsTrustWhenTheRepositoryDefinesPrograms()
    {
        _repository.WriteHook("pre-commit", "exit 0");
        await using var context = await OpenAsync();
        TestRepository.DamageFile(Index, ObjectDamage.Empty);
        var untrusting = _repairs.Create(Writers.Create());

        await Should.ThrowAsync<WritesNotAllowedException>(() => RepairAsync(untrusting, context));

        new FileInfo(Index).Length.ShouldBe(0);
        _repairs.Count.ShouldBe(0);
    }

    [Fact]
    public async Task Repair_OfAWorktreeRepairsItsOwnIndex()
    {
        var path = Path.Combine(_outside.FullName, "worktree");
        _repository.Git("worktree", "add", "--quiet", "-b", "topic", path);
        var main = await File.ReadAllBytesAsync(Index, Token);
        await using var context = await Infrastructure.Repositories.OpenAsync(path);
        await File.WriteAllBytesAsync(Path.Combine(context.GitDirectory, "index"), [], Token);
        _repository.DamageObject(IdOf("HEAD:a.txt"), ObjectDamage.Empty);

        var result = await RepairAsync(context);

        result.IsIndexRepaired.ShouldBeTrue();
        result.Restored.ShouldHaveSingleItem().Path.ShouldBe("a.txt");
        (await File.ReadAllBytesAsync(Index, Token)).ShouldBe(main);
        GitCli.Expect(path, null, ["status", "--porcelain"]).ShouldBeEmpty();
    }

    [Fact]
    public async Task Repair_OfABareRepositoryLeavesNoDamagedObject()
    {
        var path = Path.Combine(_outside.FullName, "bare.git");
        GitCli.Expect(_repository.Path, null, ["clone", "--quiet", "--bare", "--no-hardlinks", _repository.Path, path]);
        var id = IdOf("HEAD:a.txt");
        var file = Path.Combine(path, "objects", id[..2], id[2..]);
        File.SetAttributes(file, FileAttributes.Normal);
        await File.WriteAllBytesAsync(file, [], Token);
        await using var context = await Infrastructure.Repositories.OpenAsync(path);

        var result = await RepairAsync(context);

        result.Lost.ShouldHaveSingleItem().Path.ShouldBe("a.txt");
        File.Exists(file).ShouldBeFalse();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public async Task Repair_GoesOnAfterAnInterruption(int commands)
    {
        SkipWithoutLogFiles();
        _repository.Git("commit", "--quiet", "--allow-empty", "--message", "Third");
        var ids = new[] { "HEAD", "HEAD~1", "HEAD^{tree}", "HEAD:dir", "HEAD:a.txt" }.Select(IdOf).ToList();
        var (state, files) = (State(), Files());
        await using var context = await OpenAsync();
        ids.ForEach(id => _repository.DamageObject(id, ObjectDamage.Empty));
        var interrupted = _repairs.Create(Writers.CreateTrusting(runner: new InterruptedGitRunner(Runners.Create(), commands)));

        await Should.ThrowAsync<PowerFailureException>(() => RepairAsync(interrupted, context));
        await RepairAsync(context);

        State().ShouldBe(state);
        Files().ShouldBe(files);
    }

    [Fact]
    public async Task Check_NamesWhatIsMissing()
    {
        await using var context = await OpenAsync();
        (await _repairs.Service.CheckAsync(context, Token)).ShouldBe(new RepositoryCheck(IsWhole: true, [], 0), RepositoryCheckComparer.Instance);
        var id = IdOf("HEAD~1:a.txt");
        _repository.DamageObject(id, ObjectDamage.Deleted);

        var check = await _repairs.Service.CheckAsync(context, Token);

        check.IsWhole.ShouldBeFalse();
        check.Problems.ShouldContain(line => line.Contains(id) && line.Contains("a.txt"));
        check.Count.ShouldBe(check.Problems.Count);
    }

    [Fact]
    public async Task Check_TakesABranchWithoutCommitsForWhole()
    {
        _repository.Git("switch", "--quiet", "--orphan", "empty");
        await using var context = await OpenAsync();

        (await _repairs.Service.CheckAsync(context, Token)).ShouldBe(new RepositoryCheck(IsWhole: true, [], 0), RepositoryCheckComparer.Instance);
    }

    [Theory]
    [InlineData(ObjectDamage.Empty)]
    [InlineData(ObjectDamage.Zeros)]
    public async Task Check_SaysWhenGitCannotGoOn(ObjectDamage damage)
    {
        await using var context = await OpenAsync();
        _repository.DamageObject(IdOf("HEAD~1^{tree}"), damage);

        var check = await _repairs.Service.CheckAsync(context, Token);

        check.IsWhole.ShouldBeFalse();
        check.Problems.ShouldNotBeEmpty();
    }

    private sealed class RepositoryCheckComparer : IEqualityComparer<RepositoryCheck>
    {
        public static RepositoryCheckComparer Instance { get; } = new();

        public bool Equals(RepositoryCheck? x, RepositoryCheck? y) => x!.IsWhole == y!.IsWhole && x.Problems.SequenceEqual(y.Problems, StringComparer.Ordinal) && x.Count == y.Count;

        public int GetHashCode(RepositoryCheck obj) => obj.Count;
    }

    [Fact]
    public async Task Inspect_StartsNoCommandForEachDirectory()
    {
        for (var i = 0; i < 100; i++)
        {
            _repository.WriteFile($"many/{i}/file.txt", $"{i}\n");
        }

        _repository.Commit("Many");
        _repository.WriteFile("many/1/file.txt", "changed\n").Commit("Last");
        var tree = IdOf("HEAD^{tree}");
        _repository.DamageObject(tree, ObjectDamage.Empty);
        TestRepository.DamageFile(Index, ObjectDamage.Empty);
        using var runner = new ObservedGitRunner(Runners.Create());
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path, runner);

        var plan = await RepairService.InspectAsync(context, Token);

        plan.Objects.ShouldHaveSingleItem().ShouldSatisfyAllConditions(found => found.Id.ShouldBe(tree), found => found.Source.ShouldBe(ObjectSource.WorkingTree));
        runner.Requests.Count.ShouldBeLessThan(60);
    }

    [Fact]
    public async Task Repair_LeavesAnIndexThatAnotherProgramHasWrittenMeanwhile()
    {
        _repository.WriteFile("staged.txt", "staged\n");
        TestRepository.DamageFile(Index, ObjectDamage.Zeros);
        using var runner = new ObservedGitRunner(Runners.Create()) { Meanwhile = AfterCommand };
        await using var context = await OpenAsync();
        var plan = await RepairService.InspectAsync(context, Token);
        plan.Index.ShouldBe(IndexCondition.Repairable);

        var result = await _repairs.Create(Writers.CreateTrusting(runner: runner)).RepairAsync(context, RequestOf(plan), Token);

        result.IsIndexRepaired.ShouldBeFalse();
        result.Problem.ShouldBeNull();
        result.Left.Index.ShouldBe(IndexCondition.Whole);
        _repository.Git("status", "--porcelain").ShouldBe("A  staged.txt");
        IndexesAside().ShouldBeEmpty();
        File.Exists(Index + ".lock").ShouldBeFalse();

        void AfterCommand(GitRequest request)
        {
            if (request.Subcommand == "read-tree")
            {
                File.Delete(Index);
                _repository.Git("read-tree", "HEAD");
                _repository.Git("add", "staged.txt");
            }
        }
    }

    [Fact]
    public async Task Repair_GoesOnWhenADamagedFileCannotBeTakenAway()
    {
        var (held, free) = (IdOf("HEAD:a.txt"), IdOf("HEAD:dir/sub/c.txt"));
        await using var context = await OpenAsync();
        _repository.DamageObject(held, ObjectDamage.Empty);
        _repository.DamageObject(free, ObjectDamage.Empty);
        using (HeldFile.Hold(_repository.ObjectFile(held)))
        {
            var result = await RepairAsync(context);

            result.Restored.ShouldHaveSingleItem().Id.ShouldBe(free);
            result.Lost.ShouldHaveSingleItem().Id.ShouldBe(held);
            result.Problem.ShouldNotBeNull().ShouldContain(held[2..]);
        }

        (await RepairAsync(context)).Restored.ShouldHaveSingleItem().Id.ShouldBe(held);
        (await _repairs.Service.CheckAsync(context, Token)).IsWhole.ShouldBeTrue();
    }

    [Fact]
    public async Task Repair_ChangesNothingWhenItCannotKeepTheCopies()
    {
        var id = IdOf("HEAD:a.txt");
        await using var context = await OpenAsync();
        _repository.DamageObject(id, ObjectDamage.Zeros);
        var file = Path.Combine(_outside.FullName, "file");
        await File.WriteAllTextAsync(file, string.Empty, Token);
        var options = Options.Create(new RepairOptions { Directory = Path.Combine(file, "repairs") });
        var repairs = new RepairService(Writers.CreateTrusting(), new RepairStore(options, TimeProvider.System, NullLogger<RepairStore>.Instance), options);

        (await Should.ThrowAsync<DamagedFilesNotCopiedException>(() => RepairAsync(repairs, context))).Message.ShouldContain(options.Value.Directory);

        File.Exists(_repository.ObjectFile(id)).ShouldBeTrue();
    }

    /// <summary>Only the end of the file is wrong, so git may still read it, and nothing else has the content.</summary>
    [Theory]
    [InlineData(5)]
    [InlineData(4096)]
    [InlineData(-1)]
    [InlineData(-4)]
    public async Task Repair_KeepsWhatADamagedFileStillHas(int added)
    {
        foreach (var revision in new[] { "HEAD~1:a.txt", "HEAD~1", "HEAD~1^{tree}", "HEAD" })
        {
            _repository.WriteFile("a.txt", "the only copy is in the object\n");
            var id = IdOf(revision);
            var file = _repository.ObjectFile(id);
            var content = await File.ReadAllBytesAsync(file, Token);
            var before = _repository.Git("cat-file", "-p", id);
            File.SetAttributes(file, FileAttributes.Normal);
            await File.WriteAllBytesAsync(file, added > 0 ? [.. content, .. new byte[added]] : content[..^-added], Token);
            File.SetAttributes(file, FileAttributes.ReadOnly);
            await using var context = await OpenAsync();

            var result = await RepairAsync(context);

            var restored = result.Restored.ShouldHaveSingleItem();
            (restored.Id, restored.Source).ShouldBe((id, ObjectSource.DamagedFile));
            result.Lost.ShouldBeEmpty();
            _repository.Git("cat-file", "-p", id).ShouldBe(before);
            File.GetAttributes(file).ShouldBe(FileAttributes.ReadOnly);
            (await _repairs.Service.CheckAsync(context, Token)).IsWhole.ShouldBeTrue();
        }
    }

    [Fact]
    public async Task Repair_KeepsWhatADamagedFileStillHasWhenItsPackIsDamagedToo()
    {
        _repository.WriteFile("big.txt", string.Join('\n', Enumerable.Range(0, 2000))).Commit("Big");
        var id = IdOf("HEAD:big.txt");
        var loose = await File.ReadAllBytesAsync(_repository.ObjectFile(id), Token);
        _repository.Git("gc", "--quiet");
        await DamagePackAsync(id);
        Directory.CreateDirectory(Path.GetDirectoryName(_repository.ObjectFile(id))!);
        await File.WriteAllBytesAsync(_repository.ObjectFile(id), [.. loose, 0, 0, 0], Token);
        _repository.WriteFile("big.txt", "changed since\n");
        await using var context = await OpenAsync();

        var result = await RepairAsync(context);

        result.Restored.ShouldHaveSingleItem().Source.ShouldBe(ObjectSource.DamagedFile);
        GitCli.Run(_repository.Path, null, ["cat-file", "blob", id]).StandardOutput.ShouldStartWith("0\n1\n2\n");
    }

    /// <summary>Nothing says any more which file the commit had it for.</summary>
    [Fact]
    public async Task Repair_FindsAFileThatNothingNames()
    {
        SkipWithoutLogFiles();
        _repository.WriteFile("new.txt", "new\n").WriteFile("a.txt", "third\n").Commit("Third");
        var (file, commit, tree) = (IdOf("HEAD:new.txt"), IdOf("HEAD"), IdOf("HEAD^{tree}"));
        foreach (var id in new[] { file, commit, tree })
        {
            _repository.DamageObject(id, ObjectDamage.Empty);
        }

        TestRepository.DamageFile(Index, ObjectDamage.Empty);
        _repository.WriteFile("a.txt", "changed since\n");
        await using var context = await OpenAsync();

        var result = await RepairAsync(context);

        var restored = result.Restored.Single(restored => restored.Id == file);
        (restored.Kind, restored.Path, restored.Source).ShouldBe((BrokenObjectKind.File, "new.txt", ObjectSource.WorkingTree));
        result.Lost.Select(lost => lost.Id).ShouldBe([tree]);
    }

    [Theory]
    [InlineData("moved")]
    [InlineData("added")]
    [InlineData("on a branch")]
    public async Task Repair_BringsTheCommitOfASubmoduleBack(string change)
    {
        SkipWithoutLogFiles();
        using var other = TestRepository.Create();
        other.WriteFile("in.txt", "in\n").Commit("Inside");
        var path = _repository.FullPath("module");
        GitCli.Expect(_repository.Path, null, ["clone", "--quiet", other.Path, path]);
        if (change != "added")
        {
            _repository.Git("add", "module");
            _repository.Commit("Module");
            other.WriteFile("in.txt", "more\n").Commit("More");
            GitCli.Expect(path, null, ["pull", "--quiet"]);
        }

        if (change != "on a branch")
        {
            GitCli.Expect(path, null, ["checkout", "--quiet", "--detach"]);
        }
        else
        {
            GitCli.Expect(path, null, ["pack-refs", "--all"]);
        }

        _repository.Git("add", "module");
        _repository.Git("commit", "--quiet", "--message", "Last");
        var ids = new[] { IdOf("HEAD"), IdOf("HEAD^{tree}") };
        var (state, files) = (State(), Files());
        await using var context = await OpenAsync();
        ids.ToList().ForEach(id => _repository.DamageObject(id, ObjectDamage.Empty));
        TestRepository.DamageFile(Index, ObjectDamage.Empty);

        var result = await RepairAsync(context);

        result.Restored.Select(restored => restored.Id).ShouldBe(ids, ignoreOrder: true);
        Files().ShouldBe(files);
        State().ShouldBe(state);
    }

    /// <summary>The older commit still says which of the many files have not changed.</summary>
    [Fact]
    public async Task Repair_BringsBackACommitAfterOneThatCannotBeRead()
    {
        SkipWithoutLogFiles();
        for (var number = 0; number < 40; number++)
        {
            _repository.WriteFile($"many/{number}.txt", $"{number}\n");
        }

        _repository.Commit("Many files");
        _repository.WriteFile("dir/b.txt", "overwritten later\n").Commit("Lost");
        var overwritten = IdOf("HEAD:dir/b.txt");
        var ids = new List<string> { IdOf("HEAD^{tree}"), IdOf("HEAD:dir") };
        _repository.WriteFile("dir/b.txt", "last\n").Commit("Last");
        ids.AddRange([IdOf("HEAD^{tree}"), IdOf("HEAD:dir")]);
        await using var context = await OpenAsync();
        ids.Append(overwritten).ToList().ForEach(id => _repository.DamageObject(id, ObjectDamage.Empty));
        TestRepository.DamageFile(Index, ObjectDamage.Empty);
        _repository.WriteFile("many/7.txt", "changed since\n");

        var result = await RepairAsync(context);

        result.Restored.Select(restored => restored.Id).ShouldBe(ids, ignoreOrder: true);
        result.Lost.ShouldHaveSingleItem().Id.ShouldBe(overwritten);
        result.IsIndexRepaired.ShouldBeTrue();
        _repository.Git("status", "--porcelain").ShouldBe(" M many/7.txt");
    }

    [Fact]
    public async Task Repair_BringsBackACommitThatDeletedADirectoryWhichCannotBeRead()
    {
        SkipWithoutLogFiles();
        _repository.WriteFile("lib/a.txt", "a\n").WriteFile("lib/old/x.txt", "x\n").Commit("Library");
        var gone = IdOf("HEAD:lib/old");
        _repository.DeleteFile("lib/old/x.txt").Commit("Smaller");
        var ids = new[] { IdOf("HEAD:lib"), IdOf("HEAD^{tree}") };
        await using var context = await OpenAsync();
        ids.Append(gone).ToList().ForEach(id => _repository.DamageObject(id, ObjectDamage.Empty));
        TestRepository.DamageFile(Index, ObjectDamage.Empty);

        var result = await RepairAsync(context);

        result.Restored.Select(restored => restored.Id).ShouldBe(ids, ignoreOrder: true);
        result.IsIndexRepaired.ShouldBeTrue();
        _repository.Git("status", "--porcelain").ShouldBeEmpty();
    }

    /// <summary>git stores nothing that the other repository has, whole or not.</summary>
    [Fact]
    public async Task Repair_NamesTheRepositoryThatADamagedObjectIsBorrowedFrom()
    {
        var path = Path.Combine(_outside.FullName, "shared");
        GitCli.Expect(_repository.Path, null, ["clone", "--quiet", "--shared", _repository.Path, path]);
        var id = IdOf("HEAD:a.txt");
        await using var context = await Infrastructure.Repositories.OpenAsync(path);
        _repository.DamageObject(id, ObjectDamage.Empty);

        var plan = await RepairService.InspectAsync(context, Token);

        var found = plan.Objects.ShouldHaveSingleItem();
        (found.Id, found.Source, found.IsMissing).ShouldBe((id, ObjectSource.None, true));
        Path.GetFullPath(found.BorrowedFrom.ShouldNotBeNull()).ShouldBe(Path.GetFullPath(Path.Combine(RepositoryPath.WithoutLinks(_repository.GitDirectory), "objects")));
    }

    /// <summary>git tells its type and size, but cannot read it.</summary>
    [Fact]
    public async Task Inspect_ReadsTheBorrowedFilesOfTheLastCommit()
    {
        _repository.WriteFile("big.txt", string.Join('\n', Enumerable.Range(0, 5000))).Commit("Big");
        var path = Path.Combine(_outside.FullName, "shared");
        GitCli.Expect(_repository.Path, null, ["clone", "--quiet", "--shared", _repository.Path, path]);
        var id = IdOf("HEAD:big.txt");
        await using var context = await Infrastructure.Repositories.OpenAsync(path);
        (await RepairService.InspectAsync(context, Token)).Objects.ShouldBeEmpty();
        _repository.DamageObject(id, ObjectDamage.Half);

        var plan = await RepairService.InspectAsync(context, Token);

        var found = plan.Objects.ShouldHaveSingleItem();
        (found.Id, found.Path).ShouldBe((id, "big.txt"));
        found.BorrowedFrom.ShouldNotBeNull();
    }

    /// <summary>Some commands of git read such a file, and others fail.</summary>
    [Fact]
    public async Task Inspect_FindsWhatFollowsTheEndOfABorrowedFile()
    {
        var path = Path.Combine(_outside.FullName, "shared");
        GitCli.Expect(_repository.Path, null, ["clone", "--quiet", "--shared", _repository.Path, path]);
        var id = IdOf("HEAD:a.txt");
        await using var context = await Infrastructure.Repositories.OpenAsync(path);
        _repository.DamageObject(id, ObjectDamage.Longer);

        var found = (await RepairService.InspectAsync(context, Token)).Objects.ShouldHaveSingleItem();

        (found.Id, found.Source, found.IsInDamagedPack).ShouldBe((id, ObjectSource.None, false));
        found.BorrowedFrom.ShouldNotBeNull();
    }

    /// <summary>What was pushed to the lender is still here too, and git reads that.</summary>
    [Fact]
    public async Task Inspect_DoesNotNameADamagedBorrowedFileThatTheRepositoryHasItself()
    {
        var path = Path.Combine(_outside.FullName, "shared");
        GitCli.Expect(_repository.Path, null, ["clone", "--quiet", "--shared", _repository.Path, path]);
        GitCli.Expect(path, null, ["-c", "user.name=Test", "-c", "user.email=test@example.com", "commit", "--quiet", "--allow-empty", "--message", "Third"]);
        GitCli.Expect(path, null, ["push", "--quiet", "origin", "HEAD:refs/heads/pushed"]);
        await using var context = await Infrastructure.Repositories.OpenAsync(path);
        _repository.DamageObject(IdOf("pushed"), ObjectDamage.Zeros);

        (await RepairService.InspectAsync(context, Token)).Objects.ShouldBeEmpty();
    }

    /// <summary>git reads the packed one of the lender.</summary>
    [Fact]
    public async Task Inspect_DoesNotNameADamagedBorrowedFileThatIsAlsoInAPack()
    {
        var path = Path.Combine(_outside.FullName, "shared");
        GitCli.Expect(_repository.Path, null, ["clone", "--quiet", "--shared", _repository.Path, path]);
        _repository.Git("repack", "-a", "--quiet");
        await using var context = await Infrastructure.Repositories.OpenAsync(path);
        _repository.DamageObject(IdOf("HEAD:a.txt"), ObjectDamage.Longer);

        (await RepairService.InspectAsync(context, Token)).Objects.ShouldBeEmpty();
    }

    [Fact]
    public async Task Repair_DoesNotTakeABorrowedObjectForAPackedOne()
    {
        var path = Path.Combine(_outside.FullName, "shared");
        GitCli.Expect(_repository.Path, null, ["clone", "--quiet", "--shared", _repository.Path, path]);
        var id = IdOf("HEAD:a.txt");
        var file = Path.Combine(path, ".git", "objects", id[..2], id[2..]);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        await File.WriteAllBytesAsync(file, [], Token);
        _repository.DamageObject(id, ObjectDamage.Shorter);
        await using var context = await Infrastructure.Repositories.OpenAsync(path);

        var found = (await RepairService.InspectAsync(context, Token)).Objects.ShouldHaveSingleItem();

        (found.Id, found.IsInDamagedPack).ShouldBe((id, false));
        found.BorrowedFrom.ShouldNotBeNull();
    }

    /// <summary>The working tree has the content of the directory, but git stores nothing that the other repository has.</summary>
    [Theory]
    [InlineData("HEAD^{tree}")]
    [InlineData("HEAD:dir")]
    public async Task Inspect_OffersNoIndexWhenADirectoryOfTheLastCommitIsBorrowedAndDamaged(string directory)
    {
        var path = Path.Combine(_outside.FullName, "shared");
        GitCli.Expect(_repository.Path, null, ["clone", "--quiet", "--shared", _repository.Path, path]);
        var id = IdOf(directory);
        await using var context = await Infrastructure.Repositories.OpenAsync(path);
        _repository.DamageObject(id, ObjectDamage.Empty);
        TestRepository.DamageFile(Path.Combine(path, ".git", "index"), ObjectDamage.Empty);

        var plan = await RepairService.InspectAsync(context, Token);

        plan.Index.ShouldBe(IndexCondition.HeadUnreadable);
        plan.Objects.ShouldHaveSingleItem().Id.ShouldBe(id);
    }

    [Theory]
    [InlineData("HEAD^{tree}", BrokenObjectKind.Directory)]
    [InlineData("HEAD", BrokenObjectKind.Commit)]
    public async Task Inspect_OffersNoIndexWhenThePackWithTheLastCommitIsDamaged(string revision, BrokenObjectKind kind)
    {
        var id = IdOf(revision);
        _repository.Git("repack", "-a", "-d", "--quiet");
        await DamagePackAsync(id);
        await using var context = await OpenAsync();
        TestRepository.DamageFile(Index, ObjectDamage.Empty);

        var plan = await RepairService.InspectAsync(context, Token);

        plan.Index.ShouldBe(IndexCondition.HeadUnreadable);
        var found = plan.Objects.Single(found => found.Id == id);
        (found.Kind, found.Source, found.IsInDamagedPack, found.IsMissing).ShouldBe((kind, ObjectSource.None, true, true));
    }

    /// <summary>A disk image or a video that came later must not hide the files of the last commit.</summary>
    [Fact]
    public async Task Repair_FindsTheFilesOfTheLastCommitBesideALargeOne()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows takes the space of the whole file.");
        SkipWithoutLogFiles();
        var before = Objects();
        _repository.WriteFile("new/one.txt", "one\n").WriteFile("a.txt", "changed\n").Commit("Third");
        var lost = Objects().Except(before).ToList();
        await using var context = await OpenAsync();
        foreach (var file in lost.Append(Index))
        {
            TestRepository.DamageFile(file, ObjectDamage.Empty);
        }

        await using (var large = File.Create(_repository.FullPath("disk.img")))
        {
            large.SetLength(5L << 30);
        }

        var plan = await RepairService.InspectAsync(context, Token);
        var result = await RepairAsync(context);

        plan.SkippedFiles.ShouldBe(1);
        (plan.Index, plan.Objects.Count(found => found.Source == ObjectSource.None)).ShouldBe((IndexCondition.Repairable, 0));
        (result.Restored.Count, result.Lost.Count, result.IsIndexRepaired).ShouldBe((lost.Count, 0, true));
        _repository.Git("status", "--porcelain").ShouldBe("?? disk.img");

        List<string> Objects() => [.. Directory.EnumerateFiles(Path.Combine(_repository.GitDirectory, "objects"), "*", SearchOption.AllDirectories)];
    }

    /// <summary>Nobody ever writes to them.</summary>
    [Fact]
    public async Task Inspect_WaitsForNoPipe()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has none in a folder.");
        SkipWithoutLogFiles();
        await using var context = await OpenAsync();
        var id = IdOf("HEAD:a.txt");
        _repository.DamageObject(id, ObjectDamage.Empty);
        foreach (var file in new[] { Path.Combine(_repository.GitDirectory, "COMMIT_EDITMSG"), Path.Combine(_repository.GitDirectory, "logs", "refs", "heads", "pipe") })
        {
            await Pipe.CreateAsync(file, Token);
        }

        var plan = await Task.Run(() => RepairService.InspectAsync(context, Token), Token).WaitAsync(TimeSpan.FromSeconds(30), Token);
        var result = await Task.Run(() => RepairAsync(context), Token).WaitAsync(TimeSpan.FromSeconds(30), Token);

        plan.Objects.ShouldHaveSingleItem().Id.ShouldBe(id);
        result.Restored.ShouldHaveSingleItem().Id.ShouldBe(id);
    }

    [Fact]
    public async Task Repair_UncoversTheCopyInABorrowedRepository()
    {
        var path = Path.Combine(_outside.FullName, "shared");
        GitCli.Expect(_repository.Path, null, ["clone", "--quiet", "--shared", _repository.Path, path]);
        var id = IdOf("HEAD~1:a.txt");
        var file = Path.Combine(path, ".git", "objects", id[..2], id[2..]);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        await File.WriteAllBytesAsync(file, [], Token);
        await using var context = await Infrastructure.Repositories.OpenAsync(path);

        var plan = await RepairService.InspectAsync(context, Token);
        var result = await RepairAsync(context);

        plan.Objects.ShouldHaveSingleItem().Source.ShouldBe(ObjectSource.Repository);
        result.Restored.ShouldHaveSingleItem().Id.ShouldBe(id);
        GitCli.Expect(path, null, ["cat-file", "blob", id]).ShouldBe("first");
    }

    [Fact]
    public async Task Repair_DoesNotCallACopyInAPackRestoredThatIsDamagedToo()
    {
        var id = IdOf("HEAD");
        var loose = await File.ReadAllBytesAsync(_repository.ObjectFile(id), Token);
        _repository.Git("repack", "-a", "-d", "--quiet");
        await DamagePackAsync(id);
        Directory.CreateDirectory(Path.GetDirectoryName(_repository.ObjectFile(id))!);
        await File.WriteAllBytesAsync(_repository.ObjectFile(id), loose[..10], Token);
        await using var context = await OpenAsync();

        var plan = await RepairService.InspectAsync(context, Token);
        var result = await RepairAsync(context);

        var found = plan.Objects.Single(found => found.Id == id);
        (found.Source, found.IsInDamagedPack).ShouldBe((ObjectSource.None, true));
        result.Restored.ShouldNotContain(restored => restored.Id == id);
    }

    private string[] IndexesAside() => Directory.GetFileSystemEntries(_repository.GitDirectory, "burl-index*");

    /// <summary>Overwrites a part of an object in the only pack.</summary>
    private async Task DamagePackAsync(string id)
    {
        var pack = Directory.EnumerateFiles(Path.Combine(_repository.GitDirectory, "objects", "pack"), "*.pack").Single();
        var offset = int.Parse(
            _repository.Git("verify-pack", "--verbose", Path.ChangeExtension(pack, ".idx")).Split('\n').Single(line => line.StartsWith(id, StringComparison.Ordinal)).Split(' ', StringSplitOptions.RemoveEmptyEntries)[4],
            CultureInfo.InvariantCulture);
        File.SetAttributes(pack, FileAttributes.Normal);
        var content = await File.ReadAllBytesAsync(pack, Token);
        content.AsSpan(offset + 30, 20).Clear();
        await File.WriteAllBytesAsync(pack, content, Token);
    }

    [Fact]
    public async Task Inspect_WritesNothingWithASparseIndex()
    {
        await using var context = await OpenAsync();
        Assert.SkipUnless(context.Capabilities.ListsSparseIndex, "git writes directories to list a sparse index.");
        _repository.WriteFile("left/out/d.txt", "d\n").WriteFile("left/e.txt", "e\n").Commit("Third");
        _repository.Git("sparse-checkout", "init", "--cone", "--sparse-index");
        _repository.Git("sparse-checkout", "set", "dir");
        _repository.WriteFile("dir/b.txt", "changed\n").Git("add", "dir/b.txt");
        _repository.Git("ls-files", "--stage", "--sparse").ShouldContain("left/");
        var stored = Stored();

        (await RepairService.InspectAsync(context, Token)).Objects.ShouldBeEmpty();
        Stored().ShouldBe(stored);

        var id = IdOf("HEAD:left/out/d.txt");
        _repository.DamageObject(id, ObjectDamage.Empty);
        (await RepairService.InspectAsync(context, Token)).Objects.ShouldHaveSingleItem().ShouldSatisfyAllConditions(found => found.Id.ShouldBe(id), found => found.Path.ShouldBe("left/out/d.txt"));

        string Stored() => string.Join('\n', Directory.EnumerateFiles(Path.Combine(_repository.GitDirectory, "objects"), "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal));
    }
}
