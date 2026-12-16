using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace Burl.Host.Security;

/// <summary>Random secret generated at startup. Every request must present it (header or session cookie).</summary>
internal sealed class SessionToken
{
    private readonly byte[] _bytes;

    public SessionToken()
    {
        Value = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        _bytes = Encoding.ASCII.GetBytes(Value);
    }

    public string Value { get; }

    /// <summary>Constant-time comparison, so response timing reveals nothing about the token.</summary>
    public bool Matches(string? candidate) =>
        candidate is not null && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(candidate), _bytes);
}
