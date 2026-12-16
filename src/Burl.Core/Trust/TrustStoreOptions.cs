using System.ComponentModel.DataAnnotations;

namespace Burl.Core.Trust;

public sealed class TrustStoreOptions
{
    /// <summary>JSON file that lists the trusted repositories.</summary>
    [Required]
    public string FilePath { get; set; } = string.Empty;
}
