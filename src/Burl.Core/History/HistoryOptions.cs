using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;

namespace Burl.Core.History;

/// <summary>Settings of the history list.</summary>
public sealed class HistoryOptions
{
    public const string SectionName = "Burl:History";

    /// <summary>A first page slower than this suggests writing a commit-graph when the repository has none.</summary>
    [Range(typeof(TimeSpan), "00:00:00", "00:10:00")]
    public TimeSpan SlowFirstPage { get; set; } = TimeSpan.FromSeconds(1);
}

[OptionsValidator]
public sealed partial class HistoryOptionsValidator : IValidateOptions<HistoryOptions>;
