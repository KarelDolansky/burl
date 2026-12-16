using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

namespace Burl.Host.Security;

/// <summary>Reads the bound port from Kestrel, which resolves port 0 to a random free port at start.</summary>
internal sealed class KestrelLocalEndpoint(IServer server) : ILocalEndpoint
{
    private int _port;

    public int Port
    {
        get
        {
            if (_port == 0)
            {
                var address = server.Features.Get<IServerAddressesFeature>()?.Addresses.SingleOrDefault()
                    ?? throw new InvalidOperationException("The server has not started yet.");
                _port = new Uri(address).Port;
            }

            return _port;
        }
    }

    public string Authority => $"127.0.0.1:{Port}";

    public Uri Origin => new($"http://{Authority}/");
}
