using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Burl.Host.Features.App;

namespace Burl.Host.Instance;

/// <summary>A launch forwarded by a second process.</summary>
/// <param name="Version">The oldest protocol that carries the launch.</param>
/// <param name="Launch">The launch.</param>
/// <param name="Id">The same whenever this launch is sent again; <see langword="null"/> from versions that send none.</param>
internal sealed record ForwardRequest(int Version, LaunchRequest Launch, Guid? Id = null);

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

    /// <summary>
    /// Longest accepted message. A shell can pass 2 MiB of arguments, such as the paths of <c>burl log</c>, and JSON writes
    /// a character outside ASCII as up to six bytes.
    /// </summary>
    public const int MaxMessageBytes = 16 * 1024 * 1024;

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
        ArgumentNullException.ThrowIfNull(stream);
        var line = new MemoryStream();
        await JsonSerializer.SerializeAsync(line, message, TypeInfo<T>(), cancellationToken);
        line.WriteByte((byte)'\n');
        await stream.WriteAsync(line.GetBuffer().AsMemory(0, (int)line.Length), cancellationToken);
        await stream.FlushAsync(cancellationToken);
    }

    /// <summary>Reads the one message the other side sends.</summary>
    /// <exception cref="InvalidDataException">The message is too long, not JSON or not a <typeparamref name="T"/>.</exception>
    /// <exception cref="EndOfStreamException">The other side closed the connection first.</exception>
    public static async Task<T> ReadAsync<T>(Stream stream, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var message = new MemoryStream();
        var buffer = new byte[8 * 1024];
        while (true)
        {
            var read = await stream.ReadAsync(buffer, cancellationToken);
            if (read == 0)
            {
                throw new EndOfStreamException("The connection closed before a complete message.");
            }

            var end = Array.IndexOf(buffer, (byte)'\n', 0, read);
            message.Write(buffer, 0, end < 0 ? read : end);
            if (message.Length > MaxMessageBytes)
            {
                throw new InvalidDataException("The message is too long.");
            }

            if (end >= 0)
            {
                break;
            }
        }

        try
        {
            return JsonSerializer.Deserialize(message.GetBuffer().AsSpan(0, (int)message.Length), TypeInfo<T>())
                ?? throw new InvalidDataException("The message is empty.");
        }
        catch (JsonException e)
        {
            throw new InvalidDataException("The message is not valid JSON.", e);
        }
    }

    private static JsonTypeInfo<T> TypeInfo<T>() => (JsonTypeInfo<T>)InstanceJson.Default.GetTypeInfo(typeof(T))!;
}

/// <summary>Generated at build time: a launch that is forwarded ends before reflection over the types would pay off.</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, UseStringEnumConverter = true)]
[JsonSerializable(typeof(ForwardRequest))]
[JsonSerializable(typeof(ForwardResponse))]
internal sealed partial class InstanceJson : JsonSerializerContext;
