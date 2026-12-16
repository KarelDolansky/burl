using Burl.Core.Git;
using Microsoft.Extensions.Options;

namespace Burl.Core.Tests.Git;

public sealed class GitObjectCacheTests
{
    [Fact]
    public void Add_EvictsTheLeastRecentlyUsedEntries()
    {
        var cache = Create(capacity: 30);
        cache.Add("a", new byte[10]);
        cache.Add("b", new byte[10]);
        cache.Add("c", new byte[10]);
        cache.TryGet("a", out _).ShouldBeTrue();

        cache.Add("d", new byte[10]);

        cache.TryGet("b", out _).ShouldBeFalse();
        cache.TryGet("a", out _).ShouldBeTrue();
        cache.TryGet("c", out _).ShouldBeTrue();
        cache.TryGet("d", out _).ShouldBeTrue();
        cache.Bytes.ShouldBe(30);
    }

    [Fact]
    public void Add_SkipsContentLargerThanTheCapacity()
    {
        var cache = Create(capacity: 10);
        cache.Add("small", new byte[5]);

        cache.Add("large", new byte[11]);

        cache.TryGet("large", out _).ShouldBeFalse();
        cache.TryGet("small", out _).ShouldBeTrue();
    }

    [Fact]
    public void Add_KeepsTheFirstContentOfAnObjectId()
    {
        var cache = Create(capacity: 100);
        cache.Add("a", new byte[] { 1 });

        cache.Add("a", new byte[] { 1 });

        cache.Bytes.ShouldBe(1);
    }

    [Fact]
    public void ZeroCapacityCachesNothing()
    {
        var cache = Create(capacity: 0);

        cache.Add("a", new byte[1]);

        cache.TryGet("a", out _).ShouldBeFalse();
    }

    private static GitObjectCache Create(long capacity) =>
        new(Options.Create(new GitOptions { ObjectCacheBytes = capacity }));
}
