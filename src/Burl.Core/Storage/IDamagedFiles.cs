namespace Burl.Core.Storage;

/// <summary>A document of the user's configuration that could not be read, or only in part.</summary>
/// <param name="Path">The file.</param>
/// <param name="KeptAs">Where the file is kept as it was; <see langword="null"/> when that failed.</param>
/// <param name="Reason">What is wrong with it.</param>
/// <param name="LeftOut">JSON paths of the values that were left out, one after another; empty when the whole file was.</param>
public sealed record DamagedFile(string Path, string? KeptAs, string Reason, IReadOnlyList<string> LeftOut);

/// <summary>Told about every damaged document, so that the user learns why their settings are gone.</summary>
public interface IDamagedFiles
{
    void Report(DamagedFile file);
}
