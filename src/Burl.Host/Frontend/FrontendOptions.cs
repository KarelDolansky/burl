namespace Burl.Host.Frontend;

internal sealed class FrontendOptions
{
    public const string SectionName = "Burl:Frontend";

    /// <summary>
    /// Development only: the Vite dev server (HMR). The UI opens it instead of the embedded build;
    /// Vite proxies <c>/api</c> and <c>/auth</c> to this server.
    /// </summary>
    public Uri? DevServerUrl { get; set; }
}
