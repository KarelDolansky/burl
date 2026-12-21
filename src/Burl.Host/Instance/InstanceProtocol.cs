using System.Text.Json;
using System.Text.Json.Serialization;
using Burl.Host.Features.App;

namespace Burl.Host.Instance;

/// <summary>A launch forwarded by a second process.</summary>
internal sealed record ForwardRequest(int Version, LaunchRequest Launch);

/// <summary>The running instance's answer.</summary>
internal sealed record ForwardResponse(bool Accepted, string? Error);

/// <summary>One JSON document per line in each direction over the instance socket.</summary>
internal static class InstanceProtocol
{
    /// <summary>
    /// The newest protocol: 2 added <see cref="LaunchRequest.History"/>, 3 <see cref="LaunchRequest.Files"/>,
    /// 4 <see cref="LaunchRequest.Compare"/>.
    /// </summary>
    public const int Version = 4;

    /// <summary>The oldest protocol this instance still accepts.</summary>
    public const int MinVersion = 1;

    /// <summary>Longest accepted line; a launch request is far smaller.</summary>
    public const int MaxLineBytes = 64 * 1024;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    /// <summary>
    /// The oldest protocol that carries the launch, so a running instance of an earlier version still takes the
    /// launches it understands and refuses, with a message, the ones it would show wrongly.
    /// </summary>
    public static int VersionOf(LaunchRequest launch)
    {
        ArgumentNullException.ThrowIfNull(launch);
        return launch switch
        {
            { Compare: not null } => 4,
            { Files: not null } => 3,
            { History: not null } => 2,
            _ => MinVersion,
        };
    }

    public static async Task WriteAsync<T>(Stream stream, T message, CancellationToken cancellationToken)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(message, Json);
        await stream.WriteAsync(bytes, cancellationToken);
        await stream.WriteAsync("\n"u8.ToArray(), cancellationToken);
        await stream.FlushAsync(cancellationToken);
    }

    /// <exception cref="InvalidDataException">The line is too long, not JSON or not a <typeparamref name="T"/>.</exception>
    /// <exception cref="EndOfStreamException">The other side closed the connection first.</exception>
    public static async Task<T> ReadAsync<T>(Stream stream, CancellationToken cancellationToken)
    {
        var line = new MemoryStream();
        var buffer = new byte[1];
        while (true)
        {
            if (await stream.ReadAsync(buffer, cancellationToken) == 0)
            {
                throw new EndOfStreamException("The connection closed before a complete message.");
            }

            if (buffer[0] == (byte)'\n')
            {
                break;
            }

            if (line.Length == MaxLineBytes)
            {
                throw new InvalidDataException("The message is too long.");
            }

            line.WriteByte(buffer[0]);
        }

        try
        {
            return JsonSerializer.Deserialize<T>(line.GetBuffer().AsSpan(0, (int)line.Length), Json)
                ?? throw new InvalidDataException("The message is empty.");
        }
        catch (JsonException e)
        {
            throw new InvalidDataException("The message is not valid JSON.", e);
        }
    }
}
