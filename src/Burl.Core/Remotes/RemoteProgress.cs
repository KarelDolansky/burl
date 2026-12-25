using System.Globalization;
using System.Text.RegularExpressions;

namespace Burl.Core.Remotes;

/// <summary>One progress line of a fetch, pull or push, for example <c>Receiving objects:  45% (450/1000), 1.20 MiB | 2.00 MiB/s</c>.</summary>
/// <param name="Text">The line as git wrote it.</param>
/// <param name="Percent">The percentage of the current phase, when the line has one.</param>
/// <param name="CanCancel">Cancelling still stops the operation.</param>
public sealed partial record RemoteProgress(string Text, int? Percent, bool CanCancel)
{
    public static RemoteProgress Parse(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        var match = PercentPattern().Match(line);
        return new RemoteProgress(
            line.Trim(),
            match.Success ? int.Parse(match.Groups[1].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture) : null,
            CanCancel: true);
    }

    [GeneratedRegex(@":\s+(\d{1,3})% \(", RegexOptions.CultureInvariant)]
    private static partial Regex PercentPattern();
}

/// <summary>Takes the progress of a pull.</summary>
public interface IPullProgress : IProgress<string>
{
    /// <summary>The commits are here and git starts to change files: from now on the pull runs to its end.</summary>
    void StartWriting();
}
