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

        group.MapDelete("/recent", async (string path, SettingsStore store, CancellationToken cancellationToken) =>
                SettingsResponse.From(await store.RemoveRecentAsync(path, cancellationToken)))
            .WithName("RemoveRecentRepository")
            .WithDescription("Removes a repository from the recent list.");

        return app;
    }
}

/// <summary>The user's settings.</summary>
/// <param name="Preferences">Choices made in the UI.</param>
/// <param name="RecentRepositories">Recently opened repositories, most recent first.</param>
public sealed record SettingsResponse(Preferences Preferences, IReadOnlyList<RecentRepository> RecentRepositories)
{
    internal static SettingsResponse From(UserSettings settings) =>
        new(settings.Preferences, [.. settings.RecentRepositories.Select(RecentRepository.From)]);
}

/// <summary>A recently opened repository.</summary>
/// <param name="Path">Directory the repository was opened from.</param>
/// <param name="Name">Last segment of the path.</param>
/// <param name="Exists">The directory still exists.</param>
public sealed record RecentRepository(string Path, string Name, bool Exists)
{
    internal static RecentRepository From(string path) =>
        new(path, System.IO.Path.GetFileName(path) is { Length: > 0 } name ? name : path, Directory.Exists(path));
}
