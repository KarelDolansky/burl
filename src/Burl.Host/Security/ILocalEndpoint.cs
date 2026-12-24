namespace Burl.Host.Security;

/// <summary>The loopback address the server listens on. Known only after <see cref="LoopbackListener.Open"/>.</summary>
internal interface ILocalEndpoint
{
    int Port { get; }

    /// <summary>The only accepted <c>Host</c> header value: <c>127.0.0.1:&lt;port&gt;</c>.</summary>
    string Authority { get; }

    Uri Origin { get; }
}
