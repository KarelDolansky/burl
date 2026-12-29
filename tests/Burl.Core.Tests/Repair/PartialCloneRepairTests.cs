using Burl.Core.Git;
using Burl.Core.Repair;
using Burl.Core.Tests.Infrastructure;
using Burl.Testing;

namespace Burl.Core.Tests.Repair;

/// <summary>A clone made with <c>--filter=blob:none</c>: that objects are missing is no damage, and looking for damage downloads nothing.</summary>
public sealed class PartialCloneRepairTests : IDisposable
{
    private readonly TestRepository _source = TestRepository.Create();
    private readonly TestRepository _clone = TestRepository.Create();
    private readonly TestRepairs _repairs = new();

    public PartialCloneRepairTests()
    {
        Assert.SkipUnless(new GitCapabilities(InstalledGit.Version).NoLazyFetch, "Burl opens a partial clone only with git 2.44 or newer.");
        _source.Git("config", "uploadpack.allowFilter", "true");
        _source.Git("config", "uploadpack.allowAnySHA1InWant", "true");
        _source.WriteFile("a.txt", "first\n").Commit("First");
        _source.WriteFile("a.txt", "second\n").Commit("Second");
        _clone.Git("remote", "add", "origin", new Uri(_source.Path).AbsoluteUri);
        _clone.Git("config", "remote.origin.promisor", "true");
        _clone.Git("config", "remote.origin.partialclonefilter", "blob:none");
        _clone.Git("config", "user.name", "Alice Example");
        _clone.Git("config", "user.email", "alice@example.com");
        _clone.Git("fetch", "--quiet", "origin");
        _clone.Git("reset", "--quiet", "--hard", "origin/main");
        _clone.WriteFile("mine.txt", "mine\n").Commit("Mine");
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _repairs.Dispose();
        _clone.Dispose();
        _source.Dispose();
    }

    private string Stored() => string.Join('\n', Directory.EnumerateFiles(Path.Combine(_clone.GitDirectory, "objects"), "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal));

    [Fact]
    public async Task Inspect_TakesWhatWasNotDownloadedForNoDamage()
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_clone.Path);
        var stored = Stored();

        var plan = await RepairService.InspectAsync(context, Token);

        (plan.Index, plan.Objects.Count).ShouldBe((IndexCondition.Whole, 0));
        Stored().ShouldBe(stored);
    }

    [Fact]
    public async Task Repair_RestoresWhatIsOnlyHere()
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_clone.Path);
        var status = _clone.Git("status", "--porcelain=v2");
        var file = _clone.Git("rev-parse", "HEAD:mine.txt");
        _clone.DamageObject(file, ObjectDamage.Zeros);
        TestRepository.DamageFile(Path.Combine(_clone.GitDirectory, "index"), ObjectDamage.Empty);
        var plan = await RepairService.InspectAsync(context, Token);

        var result = await _repairs.Service.RepairAsync(context, new RepairRequest(plan.Index == IndexCondition.Repairable, [.. plan.Objects.Select(found => found.Id)]), Token);

        result.Restored.ShouldHaveSingleItem().Id.ShouldBe(file);
        result.IsIndexRepaired.ShouldBeTrue();
        _clone.Git("status", "--porcelain=v2").ShouldBe(status);
        (await _repairs.Service.CheckAsync(context, Token)).IsWhole.ShouldBeTrue();
    }
}
