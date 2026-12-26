namespace Burl.Testing;

/// <summary>What is left of the file of a git object.</summary>
public enum ObjectDamage
{
    Empty,
    Zeros,
    Half,
    HalfZeros,
    Deleted,
}
