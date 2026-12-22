using Burl.Core.Storage;
using Burl.Host.Editor;
using Burl.Host.Hosting;

namespace Burl.Host.Features.Settings;

/// <summary>
/// The user's settings file (<see cref="AppPaths.SettingsFile"/>), loaded once and written after every change.
/// Repository paths are compared case-insensitively on Windows, where the file system is.
/// </summary>
internal sealed class SettingsStore(AppPaths paths) : IDisposable
{
    public const int MaxRecentRepositories = 10;

    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private UserSettings? _settings;

    public Task<UserSettings> GetAsync(CancellationToken cancellationToken) =>
        UpdateAsync(settings => settings, save: false, cancellationToken);

    public Task<UserSettings> SetPreferencesAsync(Preferences preferences, CancellationToken cancellationToken) =>
        UpdateAsync(settings => settings with { Preferences = preferences }, save: true, cancellationToken);

    public Task<UserSettings> SetEditorAsync(EditorSettings editor, CancellationToken cancellationToken) =>
        UpdateAsync(settings => settings with { Editor = editor }, save: true, cancellationToken);

    public Task<UserSettings> SetKeyboardShortcutsAsync(KeyboardShortcuts shortcuts, CancellationToken cancellationToken) =>
        UpdateAsync(settings => settings with { KeyboardShortcuts = shortcuts }, save: true, cancellationToken);

    /// <summary>Moves the repository to the top of the recent list.</summary>
    public Task<UserSettings> AddRecentAsync(string repositoryPath, CancellationToken cancellationToken)
    {
        var key = Normalise(repositoryPath);
        return UpdateAsync(
            settings => settings with
            {
                RecentRepositories = [key, .. settings.RecentRepositories.Where(path => !PathComparer.Equals(path, key)).Take(MaxRecentRepositories - 1)],
            },
            save: true,
            cancellationToken);
    }

    public Task<UserSettings> RemoveRecentAsync(string repositoryPath, CancellationToken cancellationToken)
    {
        var key = Normalise(repositoryPath);
        return UpdateAsync(
            settings => settings with { RecentRepositories = [.. settings.RecentRepositories.Where(path => !PathComparer.Equals(path, key))] },
            save: true,
            cancellationToken);
    }

    /// <summary>The favourite refs of the repository with this common git directory.</summary>
    public async Task<IReadOnlyList<string>> GetFavouritesAsync(string commonDirectory, CancellationToken cancellationToken)
    {
        var key = Normalise(commonDirectory);
        var settings = await GetAsync(cancellationToken);
        return settings.Favourites.FirstOrDefault(entry => PathComparer.Equals(entry.Repository, key))?.Refs ?? [];
    }

    /// <summary>Replaces the favourite refs of the repository with this common git directory.</summary>
    public async Task<IReadOnlyList<string>> SetFavouritesAsync(string commonDirectory, IReadOnlyList<string> refs, CancellationToken cancellationToken)
    {
        var key = Normalise(commonDirectory);
        await UpdateAsync(
            settings => settings with
            {
                Favourites =
                [
                    .. settings.Favourites.Where(entry => !PathComparer.Equals(entry.Repository, key)),
                    .. refs.Count == 0 ? [] : new[] { new RepositoryFavourites(key, refs) },
                ],
            },
            save: true,
            cancellationToken);
        return refs;
    }

    public void Dispose() => _gate.Dispose();

    private async Task<UserSettings> UpdateAsync(Func<UserSettings, UserSettings> change, bool save, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var current = _settings ?? await JsonFile.ReadAsync<UserSettings>(paths.SettingsFile, cancellationToken) ?? new UserSettings();
            var updated = change(current);
            if (save)
            {
                await JsonFile.WriteAsync(paths.SettingsFile, updated, cancellationToken);
            }

            _settings = updated;
            return updated;
        }
        finally
        {
            _gate.Release();
        }
    }

    private static string Normalise(string repositoryPath) =>
        Core.Ssh.SshLocation.TryParse(repositoryPath, out var remote)
            ? remote.ToString()
            : Path.TrimEndingDirectorySeparator(Path.GetFullPath(repositoryPath));
}
