namespace Burl.Core.Content;

/// <summary>The file on disk is no longer the content the edit started from (another program changed or deleted it).</summary>
public sealed class FileChangedOnDiskException : Exception
{
    public FileChangedOnDiskException()
    {
    }

    public FileChangedOnDiskException(string message)
        : base(message)
    {
    }

    public FileChangedOnDiskException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Hash of the bytes on disk now; <see langword="null"/> when the file is gone.</summary>
    public string? CurrentHash { get; init; }
}

/// <summary>The text has characters the file's encoding cannot represent.</summary>
public sealed class UnrepresentableCharactersException : Exception
{
    public UnrepresentableCharactersException()
    {
    }

    public UnrepresentableCharactersException(string message)
        : base(message)
    {
    }

    public UnrepresentableCharactersException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Web name of the encoding.</summary>
    public string Encoding { get; init; } = "";

    /// <summary>The distinct characters that cannot be encoded, in order of appearance.</summary>
    public IReadOnlyList<string> Characters { get; init; } = [];
}

/// <summary>The file has bytes the chosen encoding cannot keep, so a save would change text the user did not touch.</summary>
public sealed class LossyEncodingException : Exception
{
    public LossyEncodingException()
    {
    }

    public LossyEncodingException(string message)
        : base(message)
    {
    }

    public LossyEncodingException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>The file is read-only, so Burl does not replace it.</summary>
public sealed class ReadOnlyFileException : Exception
{
    public ReadOnlyFileException()
    {
    }

    public ReadOnlyFileException(string message)
        : base(message)
    {
    }

    public ReadOnlyFileException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
