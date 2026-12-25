using Burl.Host.Cli;
using Burl.Host.Hosting;
using Burl.Host.Instance;
using Microsoft.Extensions.Configuration;

namespace Burl.Host.Tests.Instance;

public sealed class SingleInstanceTests : IDisposable
{
    private readonly DirectoryInfo _state = Directory.CreateTempSubdirectory("burl-instance-");

    public void Dispose() => _state.Delete(recursive: true);

    [Fact]
    public void Claim_TheFirstProcessIsPrimaryAndLaterOnesAreSecondary()
    {
        using var first = Create();
        using var second = Create();

        first.Claim().ShouldBe(InstanceRole.Primary);
        second.Claim().ShouldBe(InstanceRole.Secondary);
    }

    [Fact]
    public void Claim_TheLockIsFreeAgainOnceThePrimaryEnds()
    {
        using (var first = Create())
        {
            first.Claim().ShouldBe(InstanceRole.Primary);
        }

        using var next = Create();
        next.Claim().ShouldBe(InstanceRole.Primary);
    }

    [Fact]
    public void Claim_ALaterProcessTakesTheLockOnceThePrimaryLetsItGo()
    {
        using var first = Create();
        using var second = Create();
        first.Claim();
        second.Claim().ShouldBe(InstanceRole.Secondary);

        first.Release();

        second.Claim().ShouldBe(InstanceRole.Primary);
    }

    [Fact]
    public void Claim_TheSmokeTestNeverTakesPart()
    {
        using var primary = Create();
        using var smokeTest = Create(smokeTest: true);

        primary.Claim().ShouldBe(InstanceRole.Primary);
        smokeTest.Claim().ShouldBe(InstanceRole.Standalone);
    }

    [Fact]
    public void Claim_DifftoolNeverTakesPart()
    {
        using var primary = Create();
        using var difftool = Create(difftool: new DifftoolCommand(null, "app.txt", "app.txt", "Old", "New"));

        primary.Claim().ShouldBe(InstanceRole.Primary);
        difftool.Claim().ShouldBe(InstanceRole.Standalone);
    }

    [Fact]
    public void Claim_TheInstanceDirectoryIsPrivateOnUnix()
    {
        using var instance = Create();
        instance.Claim();

        var directory = Path.Combine(_state.FullName, "instance");
        if (!OperatingSystem.IsWindows())
        {
            File.GetUnixFileMode(directory).ShouldBe(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        Directory.Exists(directory).ShouldBeTrue();
    }

    [Fact]
    public void Claim_WithoutAccessToTheLockTheProcessRunsOnItsOwn()
    {
        var directory = Directory.CreateDirectory(Path.Combine(_state.FullName, "instance"));
        var file = new FileInfo(Path.Combine(directory.FullName, "instance.lock"));
        file.Create().Dispose();
        file.IsReadOnly = true;
        using var instance = Create();

        instance.Claim().ShouldBe(InstanceRole.Standalone);
        instance.Failure.ShouldBeOfType<UnauthorizedAccessException>();

        file.IsReadOnly = false;
    }

    [Fact]
    public void Claim_WithoutTheDirectoryTheProcessRunsOnItsOwn()
    {
        File.WriteAllText(Path.Combine(_state.FullName, "instance"), "not a directory");
        using var instance = Create();

        instance.Claim().ShouldBe(InstanceRole.Standalone);
        instance.Failure.ShouldBeAssignableTo<IOException>();
    }

    private SingleInstance Create(bool smokeTest = false, DifftoolCommand? difftool = null)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [AppPaths.StateDirectoryKey] = _state.FullName,
                [AppPaths.ConfigDirectoryKey] = Path.Combine(_state.FullName, "config"),
            })
            .Build();
        return new SingleInstance(AppPaths.FromConfiguration(configuration), new LaunchOptions(Browser: true, Port: null, SmokeTest: smokeTest, Difftool: difftool));
    }
}
