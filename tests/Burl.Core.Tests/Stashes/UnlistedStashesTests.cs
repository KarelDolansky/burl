using Burl.Core.Repositories;
using Burl.Core.Stashes;
using Burl.Core.Tests.Infrastructure;
using Burl.Core.Writing;
using Burl.Testing;

namespace Burl.Core.Tests.Stashes;

/// <summary>After a power failure the end of the reflog that git lists the stashes from is missing.</summary>
public sealed class UnlistedStashesTests : IDisposable
{
    public enum Damage
    {
        Empty,
        Deleted,
        LastEntryMissing,
        LastEntryOfZeros,
        AllZeros,
    }

    private readonly TestRepository _repository = TestRepository.Create();
    private readonly RepositoryWriter _writer = Writers.CreateTrusting();
    private readonly string _log;
    private readonly string _older;
    private readonly string _newer;

    public UnlistedStashesTests()
    {
        _log = Path.Combine(_repository.GitDirectory, "logs", "refs", "stash");
        _repository.WriteFile("a.txt", "a\n").WriteFile("b.txt", "b\n").Commit("First");
        _older = Stash("a.txt", "older");
        _newer = Stash("new.txt", "newer");
    }

    public static TheoryData<Damage> AllDamage => [.. Enum.GetValues<Damage>()];

    public void Dispose() => _repository.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Stash(string file, string message)
    {
        _repository.WriteFile(file, message + "\n").Git("stash", "push", "--quiet", "--include-untracked", "--message", message);
        return _repository.Git("rev-parse", "refs/stash");
    }

    private void Apply(Damage damage)
    {
        Assert.SkipUnless(_repository.HasRefFiles, "The reflogs are not in files.");
        var content = File.ReadAllBytes(_log);
        var last = Array.LastIndexOf(content, (byte)'\n', content.Length - 2) + 1;
        switch (damage)
        {
            case Damage.Empty:
                File.WriteAllBytes(_log, []);
                break;
            case Damage.Deleted:
                File.Delete(_log);
                break;
            case Damage.LastEntryMissing:
                File.WriteAllBytes(_log, content[..last]);
                break;
            case Damage.LastEntryOfZeros:
                Array.Clear(content, last, content.Length - last);
                File.WriteAllBytes(_log, content);
                break;
            case Damage.AllZeros:
                File.WriteAllBytes(_log, new byte[content.Length]);
                break;
        }
    }

    private Task<RepositoryContext> OpenAsync() => Infrastructure.Repositories.OpenAsync(_repository.Path);

    private static async Task<IReadOnlyList<(string Id, bool IsListed)>> ListAsync(RepositoryContext context) =>
        [.. (await StashService.ListAsync(context, Token)).Select(stash => (stash.Commit.Id, stash.IsListed))];

    [Theory]
    [MemberData(nameof(AllDamage))]
    public async Task AMissingStash_IsShownAndCanBeAddedAgain(Damage damage)
    {
        Apply(damage);
        var isOlderListed = damage is Damage.LastEntryMissing or Damage.LastEntryOfZeros;
        (string, bool)[] older = isOlderListed ? [(_older, true)] : [];
        await using var context = await OpenAsync();

        var stashes = await StashService.ListAsync(context, Token);

        stashes.Select(stash => (stash.Commit.Id, stash.IsListed)).ShouldBe([(_newer, false), .. older]);
        stashes[0].Name.ShouldBe("not listed");
        stashes[0].Message.ShouldBe("On main: newer");
        stashes[0].UntrackedCommit.ShouldBe(_repository.Git("rev-parse", _newer + "^3"));

        await StashWriteService.KeepAsync(_writer, context, _newer, Token);

        (await ListAsync(context)).ShouldBe([(_newer, true), .. older]);
        _repository.Git("stash", "list", "--format=%gd %H %gs").ShouldBe(string.Join('\n', [$"stash@{{0}} {_newer} On main: newer", .. isOlderListed ? [$"stash@{{1}} {_older} On main: older"] : Array.Empty<string>()]));
        _repository.Git("rev-parse", "refs/stash").ShouldBe(_newer);
        _repository.Git("status", "--porcelain").ShouldBeEmpty();
        await StashWriteService.ApplyAsync(_writer, context, _newer, pop: true, restoreIndex: true, Token);
        (await ListAsync(context)).ShouldBe(older);
    }

    /// <summary>git deletes the ref when it has no reflog, so nothing names the stash any more then.</summary>
    public static TheoryData<Damage> DamageWithAReflog => [.. Enum.GetValues<Damage>().Where(damage => damage != Damage.Deleted)];

    [Theory]
    [MemberData(nameof(DamageWithAReflog))]
    public async Task AMissingStash_IsFoundAfterTheNextOnes(Damage damage)
    {
        Apply(damage);
        var next = Stash("b.txt", "next");
        var last = Stash("b.txt", "last");
        await using var context = await OpenAsync();

        var stashes = await ListAsync(context);

        stashes.Select(stash => stash.Id).ShouldBe(damage is Damage.LastEntryMissing or Damage.LastEntryOfZeros ? [_newer, _older, next, last] : [_newer, next, last], ignoreOrder: true);
        stashes.ShouldContain((_newer, false));
        stashes.ShouldContain((last, true));
        foreach (var (id, _) in stashes.Where(stash => !stash.IsListed).Reverse())
        {
            await StashWriteService.KeepAsync(_writer, context, id, Token);
        }

        (await ListAsync(context)).ShouldBe(stashes.Select(stash => (stash.Id, true)), ignoreOrder: true);
    }

    [Fact]
    public async Task TwoMissingStashes_AreAddedInTheirOrder()
    {
        Apply(Damage.AllZeros);
        var next = Stash("b.txt", "next");
        File.AppendAllText(_log, new string('\0', 100));
        _repository.WriteFile("b.txt", "last\n");
        await using var context = await OpenAsync();
        (await ListAsync(context)).ShouldBe([(next, false), (_newer, false)]);

        (await StashWriteService.PushAsync(_writer, context, "last", includeUntracked: false, evenIfFiltered: false, Token)).ShouldBeTrue();

        (await ListAsync(context)).ShouldBe([(_repository.Git("rev-parse", "refs/stash"), true), (next, true), (_newer, true)]);
    }

    [Theory]
    [MemberData(nameof(AllDamage))]
    public async Task AMissingStash_IsAddedBeforeTheNextOne(Damage damage)
    {
        Apply(damage);
        _repository.WriteFile("b.txt", "next\n");
        await using var context = await OpenAsync();

        (await StashWriteService.PushAsync(_writer, context, "next", includeUntracked: false, evenIfFiltered: false, Token)).ShouldBeTrue();

        var next = _repository.Git("rev-parse", "refs/stash");
        (await ListAsync(context)).ShouldBe([(next, true), (_newer, true), .. damage is Damage.LastEntryMissing or Damage.LastEntryOfZeros ? [(_older, true)] : Array.Empty<(string, bool)>()]);
    }

    [Fact]
    public async Task AStashOfAReplacedEntry_IsAddedInItsPlaceBeforeTheOthers()
    {
        Apply(Damage.AllZeros);
        var next = Stash("b.txt", "next");
        await using var context = await OpenAsync();
        (await ListAsync(context)).ShouldBe([(next, false), (_newer, false)]);

        await StashWriteService.KeepAsync(_writer, context, _newer, Token);
        await StashWriteService.KeepAsync(_writer, context, next, Token);

        (await ListAsync(context)).ShouldBe([(next, true), (_newer, true)]);
    }

    [Fact]
    public async Task ADeletedStash_IsNotMissing()
    {
        _repository.Git("stash", "drop", "--quiet", "stash@{1}");
        await using var context = await OpenAsync();
        (await ListAsync(context)).ShouldBe([(_newer, true)]);
        await Should.ThrowAsync<StashNotFoundException>(() => StashWriteService.KeepAsync(_writer, context, _newer, Token));
        await Should.ThrowAsync<StashNotFoundException>(() => StashWriteService.KeepAsync(_writer, context, _older, Token));

        _repository.Git("stash", "drop", "--quiet");

        (await ListAsync(context)).ShouldBeEmpty();
    }

    [Fact]
    public async Task AMissingStash_IsNeitherAppliedNorDeleted()
    {
        Apply(Damage.LastEntryMissing);
        await using var context = await OpenAsync();

        await Should.ThrowAsync<StashNotFoundException>(() => StashWriteService.ApplyAsync(_writer, context, _newer, pop: true, restoreIndex: true, Token));
        await Should.ThrowAsync<StashNotFoundException>(() => StashWriteService.DropAsync(_writer, context, _newer, Token));

        _repository.Git("rev-parse", "refs/stash").ShouldBe(_newer);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ADamagedRef_LeavesTheStashesVisible(bool isEmpty)
    {
        Assert.SkipUnless(_repository.HasRefFiles, "The refs are not in files.");
        var file = Path.Combine(_repository.GitDirectory, "refs", "stash");
        File.WriteAllBytes(file, isEmpty ? [] : new byte[41]);
        await using var context = await OpenAsync();
        _repository.TryGit("stash", "list").StandardOutput.ShouldBeEmpty();

        (await ListAsync(context)).ShouldBe([(_newer, false), (_older, false)]);
        await Should.ThrowAsync<GitRefusedException>(() => StashWriteService.KeepAsync(_writer, context, _newer, Token));

        File.Delete(file);
        await StashWriteService.KeepAsync(_writer, context, _newer, Token);
        (await ListAsync(context)).ShouldAllBe(stash => stash.IsListed);
        (await ListAsync(context)).ShouldContain((_older, true));
    }
}
