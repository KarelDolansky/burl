using System.Runtime.Versioning;
using Burl.Host.GitHub;

namespace Burl.Host.Tests.GitHub;

public sealed class WindowsTokenStoreTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [SupportedOSPlatform("windows")]
    public async Task The_token_is_written_read_and_deleted_in_the_credential_manager()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The Windows Credential Manager exists only on Windows.");
        var store = new WindowsTokenStore($"Burl-tests/{Guid.NewGuid():N}");

        (await store.ReadAsync(Ct)).ShouldBeNull();
        await store.WriteAsync("secret-value-ž", Ct);
        (await store.ReadAsync(Ct)).ShouldBe("secret-value-ž");
        await store.WriteAsync("secret-value-2", Ct);
        (await store.ReadAsync(Ct)).ShouldBe("secret-value-2");
        await store.DeleteAsync(Ct);
        (await store.ReadAsync(Ct)).ShouldBeNull();
        await store.DeleteAsync(Ct);
    }
}
