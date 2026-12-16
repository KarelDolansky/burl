using Burl.Host.Security;

namespace Burl.Host.Tests.Infrastructure;

internal sealed class FakeLocalEndpoint(int port) : ILocalEndpoint
{
    public int Port { get; } = port;

    public string Authority => $"127.0.0.1:{Port}";

    public Uri Origin => new($"http://{Authority}/");
}
