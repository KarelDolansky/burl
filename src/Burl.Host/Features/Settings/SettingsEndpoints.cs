using Burl.Host.Editor;
using Burl.Host.Hosting;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Burl.Host.Features.Settings;

internal static class SettingsEndpoints
{
    public static IEndpointRouteBuilder MapSettingsEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/settings").WithTags("Settings");

        group.MapGet("/", async (SettingsStore store, CancellationToken cancellationToken) =>
                SettingsResponse.From(await store.GetAsync(cancellationToken)))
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

        group.MapDelete("/recent", async (string path, SettingsStore store, CancellationToken cancellationToken) =>
                SettingsResponse.From(await store.RemoveRecentAsync(path, cancellationToken)))
            .WithName("RemoveRecentRepository")
            .WithDescription("Removes a repository from the recent list.");

        return app;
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
public sealed record SettingsResponse(
    Preferences Preferences,
    IReadOnlyList<RecentRepository> RecentRepositories,
    EditorSettings Editor,
    KeyboardShortcuts KeyboardShortcuts)
{
    internal static SettingsResponse From(UserSettings settings) =>
        new(settings.Preferences, [.. settings.RecentRepositories.Select(RecentRepository.From)], settings.Editor, settings.KeyboardShortcuts);
}

/// <summary>A recently opened repository.</summary>
/// <param name="Path">Directory the repository was opened from.</param>
/// <param name="Name">Last segment of the path.</param>
/// <param name="Exists">The directory still exists.</param>
public sealed record RecentRepository(string Path, string Name, bool Exists)
{
    /// <summary>A remote repository counts as existing: checking would connect to its server.</summary>
    internal static RecentRepository From(string path)
    {
        if (Core.Ssh.SshLocation.TryParse(path, out var remote))
        {
            var folder = remote.Path.TrimEnd('/');
            return new(path, $"{folder[(folder.LastIndexOf('/') + 1)..]} on {remote.Destination.Host}", true);
        }

        return new(path, System.IO.Path.GetFileName(path) is { Length: > 0 } name ? name : path, Directory.Exists(path));
    }
}
