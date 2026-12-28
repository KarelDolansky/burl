using System.Text;

namespace Burl.Core.Remotes;

/// <summary>One ref of <c>git push --porcelain</c>: a flag, the refspec and git's summary.</summary>
/// <param name="Flag">
/// <c>' '</c> fast-forward, <c>'+'</c> forced, <c>'-'</c> deleted, <c>'*'</c> new, <c>'!'</c> rejected, <c>'='</c> up to date.
/// </param>
/// <param name="Refspec">The pushed <c>source:destination</c>.</param>
/// <param name="Summary">For example <c>[rejected] (fetch first)</c>.</param>
internal sealed record PushStatus(char Flag, string Refspec, string Summary)
{
    public PushRejection Rejection => Summary switch
    {
        _ when Summary.StartsWith("[remote rejected]", StringComparison.Ordinal) => PushRejection.RemoteRejected,
        _ when Summary.Contains("(stale info)", StringComparison.Ordinal) => PushRejection.StaleInfo,
        _ when Summary.Contains("(remote ref updated since checkout)", StringComparison.Ordinal) => PushRejection.NotIntegrated,
        _ when Summary.Contains("(fetch first)", StringComparison.Ordinal) => PushRejection.FetchFirst,
        _ when Summary.Contains("(non-fast-forward)", StringComparison.Ordinal) => PushRejection.NonFastForward,
        _ => PushRejection.Other,
    };

    /// <summary>The ref lines of the porcelain output; the <c>To</c> and <c>Done</c> lines are skipped.</summary>
    public static IReadOnlyList<PushStatus> Parse(ReadOnlySpan<byte> output)
    {
        var statuses = new List<PushStatus>();
        foreach (var line in Encoding.UTF8.GetString(output).Split('\n'))
        {
            var fields = line.Split('\t');
            if (fields.Length == 3 && fields[0].Length == 1 && " +-*!=".Contains(fields[0][0], StringComparison.Ordinal))
            {
                statuses.Add(new PushStatus(fields[0][0], fields[1], fields[2]));
            }
        }

        return statuses;
    }
}
