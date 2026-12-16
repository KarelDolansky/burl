namespace Burl.Host.Security;

/// <summary>
/// The session cookie. Its name contains the port because browsers share cookies of one host across ports,
/// so two running instances (for example a development build next to an installed one) must not overwrite each other.
/// </summary>
internal sealed class SessionCookie(ILocalEndpoint endpoint)
{
    public string Name => $"burl_session_{endpoint.Port}";

    public CookieOptions Options { get; } = new()
    {
        HttpOnly = true,
        SameSite = SameSiteMode.Strict,
        Path = "/",
        IsEssential = true,
    };
}
