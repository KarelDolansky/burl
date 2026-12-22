namespace Burl.Testing;

/// <summary>A server name of its own that the ssh stand-in (tests/Burl.FakeSsh) cannot reach during the outage.</summary>
public sealed class ServerOutage : IDisposable
{
    public ServerOutage()
    {
        Host = $"server-{Guid.NewGuid():N}.test";
        Marker = Path.Combine(Path.GetTempPath(), "burl-fake-ssh-offline-" + Host);
    }

    public string Host { get; }

    private string Marker { get; }

    public void Start() => File.WriteAllText(Marker, string.Empty);

    public void End() => File.Delete(Marker);

    public void Dispose() => End();
}
