using Burl.Core.Content;
using Burl.Core.Diff;
using Burl.Host.Cli;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Burl.Host.Features.Difftool;

/// <param name="Title">The name of the compared file.</param>
/// <param name="OldLabel">Name of the old side.</param>
/// <param name="NewLabel">Name of the new side.</param>
/// <param name="Old">Old side; missing for an added file.</param>
/// <param name="Current">New side; missing for a deleted file.</param>
/// <param name="Hunks">The changes; empty unless both sides are text or missing. They do not tell line endings apart.</param>
/// <param name="LineEndings">The line endings of both files when they are not the same.</param>
public sealed record DifftoolResponse(
    string Title,
    string OldLabel,
    string NewLabel,
    FileContent Old,
    FileContent Current,
    IReadOnlyList<Hunk> Hunks,
    LineEndingChange? LineEndings);

/// <summary>The two files of a <c>burl difftool</c> launch; the paths come only from its command line.</summary>
internal static class DifftoolEndpoints
{
    public static IEndpointRouteBuilder MapDifftoolEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/difftool").WithTags("Difftool");

        group.MapGet("/", GetAsync)
            .WithName("GetDifftoolFiles")
            .WithDescription("Reads and compares the two files of burl difftool. 404 when Burl was not started by burl difftool.");

        group.MapPost("/close", Results<NoContent, NotFound> (LaunchOptions options, IHostApplicationLifetime lifetime) =>
            {
                if (options.Difftool is null)
                {
                    return TypedResults.NotFound();
                }

                lifetime.StopApplication();
                return TypedResults.NoContent();
            })
            .WithName("CloseDifftool")
            .WithDescription("Ends burl difftool, so git goes on with the next file.");

        return app;
    }

    private static async Task<Results<Ok<DifftoolResponse>, NotFound>> GetAsync(
        LaunchOptions options,
        FilePairService service,
        CancellationToken cancellationToken,
        WhitespaceMode whitespace = WhitespaceMode.None,
        bool full = false,
        string? encoding = null)
    {
        if (options.Difftool is not { } command)
        {
            return TypedResults.NotFound();
        }

        var diff = await service.CompareAsync(command.OldFile, command.NewFile, whitespace, full, encoding, cancellationToken);
        return TypedResults.Ok(new DifftoolResponse(command.Title, command.OldLabel, command.NewLabel, diff.Old, diff.Current, diff.Hunks, diff.LineEndings));
    }
}
