using System.Runtime.CompilerServices;

namespace Burl.Host.Hosting;

internal static class EventStreams
{
    /// <summary>
    /// Ends a server-sent event stream without an error when the application stops. An event stream never ends by
    /// itself, and the graceful shutdown of Kestrel waits for open responses until its timeout.
    /// </summary>
    public static async IAsyncEnumerable<T> EndWhenStopping<T>(this IAsyncEnumerable<T> items, IHostApplicationLifetime lifetime)
    {
        var stopping = lifetime.ApplicationStopping;
        await using var enumerator = items.GetAsyncEnumerator(stopping);
        while (true)
        {
            bool hasItem;
            try
            {
                hasItem = await enumerator.MoveNextAsync();
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested)
            {
                hasItem = false;
            }

            if (!hasItem)
            {
                yield break;
            }

            yield return enumerator.Current;
        }
    }
}
