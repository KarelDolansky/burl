namespace Burl.Core.Storage;

/// <summary>A document of the user's configuration that could not be read.</summary>
/// <param name="Path">The file; its content is replaced by the defaults.</param>
/// <param name="KeptAs">Where the damaged file was moved; <see langword="null"/> when it could not be moved.</param>
/// <param name="Reason">What is wrong with it.</param>
public sealed record DamagedFile(string Path, string? KeptAs, string Reason);

/// <summary>Told about every damaged document, so that the user learns why their settings are gone.</summary>
public interface IDamagedFiles
{
    void Report(DamagedFile file);
}
