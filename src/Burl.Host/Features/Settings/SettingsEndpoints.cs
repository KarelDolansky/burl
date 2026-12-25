using Burl.Core.Files;
using Burl.Core.Ssh;
using Burl.Host.Editor;
using Burl.Host.Hosting;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Burl.Host.Features.Settings;

internal static class SettingsEndpoints
{
    public static IEndpointRouteBuilder MapSettingsEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/settings").WithTags("Settings");

        group.MapGet("/", async (SettingsStore store, IPathProbe probe, CancellationToken cancellationToken) =>
                await SettingsResponse.FromAsync(await store.GetAsync(cancellationToken), probe, cancellationToken))
            .WithName("GetSettings");

        group.MapPut("/preferences", async (Preferences preferences, SettingsStore store, CancellationToken cancellationToken) =>
                (await store.SetPreferencesAsync(preferences, cancellationToken)).Preferences)
            .WithName("SetPreferences")
            .WithDescription("Replaces the UI preferences; 400 when a value is out of range.");

        group.MapPut("/editor", SetEditorAsync)
            .WithName("SetEditorSettings")
            .WithDescription("Replaces the external editor settings; 400 when a template or preset is invalid.");

        group.MapPut("/keyboard-shortcuts", SetKeyboardShortcutsAsync)
            .WithName("SetKeyboardShortcuts")
            .WithDescription("Replaces the changes to the default keyboard shortcuts; 400 when an id or a combination is invalid.");

        group.MapDelete("/recent", async (string path, SettingsStore store, IPathProbe probe, CancellationToken cancellationToken) =>
                await SettingsResponse.FromAsync(await store.RemoveRecentAsync(path, cancellationToken), probe, cancellationToken))
            .WithName("RemoveRecentRepository")
            .WithDescription("Removes a repository from the recent list.");

        group.MapPut("/saved", SaveRepositoryAsync)
            .WithName("SaveRepository")
            .WithDescription("Adds a repository (a local path or a location on a server) to the saved list; 400 when the location is invalid or the list is full.");

        group.MapDelete("/saved", async (string location, SettingsStore store, IPathProbe probe, CancellationToken cancellationToken) =>
                await SettingsResponse.FromAsync(await store.RemoveSavedRepositoryAsync(location, cancellationToken), probe, cancellationToken))
            .WithName("RemoveSavedRepository")
            .WithDescription("Removes a repository from the saved list.");

        return app;
    }

    private static async Task<Results<Ok<SettingsResponse>, ProblemHttpResult>> SaveRepositoryAsync(
        SaveRepositoryRequest request,
        SettingsStore store,
        IPathProbe probe,
        CancellationToken cancellationToken)
    {
        var problem = InvalidLocation(request.Location);
        if (problem is null)
        {
            try
            {
                return TypedResults.Ok(await SettingsResponse.FromAsync(await store.SaveRepositoryAsync(request.Location, cancellationToken), probe, cancellationToken));
            }
            catch (InvalidOperationException ex)
            {
                problem = ex.Message;
            }
        }

        return TypedResults.Problem(
            statusCode: StatusCodes.Status400BadRequest,
            title: "Repository not saved",
            detail: problem,
            type: ProblemTypes.Base + "invalid-saved-repository");
    }

    private static string? InvalidLocation(string location)
    {
        if (string.IsNullOrWhiteSpace(location) || location.Length > 4096)
        {
            return "The location is empty or too long.";
        }

        try
        {
            return SshLocation.TryParse(location, out _) || Path.IsPathFullyQualified(location)
                ? null
                : "The location is neither an absolute path nor a location on a server ([user@]host:path or ssh://).";
        }
        catch (ArgumentException ex)
        {
            return ex.Explanation();
        }
    }

    private static async Task<Results<Ok<EditorSettings>, ProblemHttpResult>> SetEditorAsync(
        EditorSettings editor,
        SettingsStore store,
        CancellationToken cancellationToken)
    {
        if (editor.Validate() is { } problem)
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "Invalid editor settings",
                detail: problem,
                type: ProblemTypes.Base + "invalid-editor-settings");
        }

        return TypedResults.Ok((await store.SetEditorAsync(editor, cancellationToken)).Editor);
    }

    private static async Task<Results<Ok<KeyboardShortcuts>, ProblemHttpResult>> SetKeyboardShortcutsAsync(
        KeyboardShortcuts shortcuts,
        SettingsStore store,
        CancellationToken cancellationToken)
    {
        if (shortcuts.Validate() is { } problem)
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "Invalid keyboard shortcuts",
                detail: problem,
                type: ProblemTypes.Base + "invalid-keyboard-shortcuts");
        }

        return TypedResults.Ok((await store.SetKeyboardShortcutsAsync(shortcuts, cancellationToken)).KeyboardShortcuts);
    }
}

/// <summary>The user's settings.</summary>
/// <param name="Preferences">Choices made in the UI.</param>
/// <param name="RecentRepositories">Recently opened repositories, most recent first.</param>
/// <param name="Editor">External editor settings.</param>
/// <param name="KeyboardShortcuts">Changes to the default keyboard shortcuts.</param>
/// <param name="SavedRepositories">Repositories the user saved, in the order saved.</param>
public sealed record SettingsResponse(
    Preferences Preferences,
    IReadOnlyList<RecentRepository> RecentRepositories,
    EditorSettings Editor,
    KeyboardShortcuts KeyboardShortcuts,
    IReadOnlyList<RecentRepository> SavedRepositories)
{
    internal static async Task<SettingsResponse> FromAsync(UserSettings settings, IPathProbe probe, CancellationToken cancellationToken)
    {
        var recent = RecentRepository.FromAsync(settings.RecentRepositories, probe, cancellationToken);
        var saved = RecentRepository.FromAsync(settings.SavedRepositories, probe, cancellationToken);
        return new(settings.Preferences, await recent, settings.Editor, settings.KeyboardShortcuts, await saved);
    }
}

/// <summary>A repository to save.</summary>
/// <param name="Location">An absolute path, or a location on a server (<c>[user@]host:path</c>, <c>ssh://</c>).</param>
public sealed record SaveRepositoryRequest(string Location);

/// <summary>A repository in the recent or the saved list.</summary>
/// <param name="Path">The path or the ssh:// URL the repository opens from.</param>
/// <param name="Name">Last segment of the path, and the host for a repository on a server.</param>
/// <param name="Exists">
/// The directory still exists; always true on a server, which is not asked, and on a drive that does not answer.
/// </param>
public sealed record RecentRepository(string Path, string Name, bool Exists)
{
    /// <summary>Longest wait for a drive: a list says nothing about the repositories that take longer.</summary>
    private static readonly TimeSpan Limit = TimeSpan.FromMilliseconds(500);

    /// <summary>The repositories at <paramref name="paths"/>, looked at side by side.</summary>
    internal static async Task<IReadOnlyList<RecentRepository>> FromAsync(IEnumerable<string> paths, IPathProbe probe, CancellationToken cancellationToken) =>
        await Task.WhenAll(paths.Select(path => FromAsync(path, probe, cancellationToken)));

    /// <summary>A remote repository counts as existing: checking would connect to its server.</summary>
    private static async Task<RecentRepository> FromAsync(string path, IPathProbe probe, CancellationToken cancellationToken)
    {
        if (SshLocation.TryParse(path, out var remote))
        {
            var folder = remote.Path.TrimEnd('/');
            return new(path, $"{folder[(folder.LastIndexOf('/') + 1)..]} on {remote.Destination.Host}", true);
        }

        return new(path, System.IO.Path.GetFileName(path) is { Length: > 0 } name ? name : path, await ExistsAsync(path, probe, cancellationToken));
    }

    private static async Task<bool> ExistsAsync(string path, IPathProbe probe, CancellationToken cancellationToken)
    {
        try
        {
            return await probe.LookAsync(path, Limit, cancellationToken) == PathKind.Directory;
        }
        catch (DriveNotRespondingException)
        {
            return true;
        }
    }
}
