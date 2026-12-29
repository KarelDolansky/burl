namespace Burl.Testing;

/// <summary>What is left of the file of a git object.</summary>
public enum ObjectDamage
{
    Empty,
    Zeros,
    Half,
    HalfZeros,
    Deleted,

    /// <summary>With zeros after its end: the content is whole.</summary>
    Longer,

    /// <summary>Without its last bytes, which are only the checksum of the compression: the content is whole.</summary>
    Shorter,
}
