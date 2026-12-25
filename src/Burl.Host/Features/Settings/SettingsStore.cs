using System.ComponentModel.DataAnnotations;
using Burl.Core.Storage;
using Burl.Host.Cli;
using Burl.Host.Editor;
using Burl.Host.Hosting;

namespace Burl.Host.Features.Settings;

/// <summary>
/// The user's settings file (<see cref="AppPaths.SettingsFile"/>), loaded once and written after every change.
/// Local repository paths are compared case-insensitively on Windows, where the file system is; locations on servers
/// always case-sensitively. In <c>burl difftool</c>, which runs beside another Burl, changes hold only until it ends.
/// </summary>
internal sealed partial class SettingsStore(AppPaths paths, IDamagedFiles damagedFiles, LaunchOptions options, ILogger<SettingsStore> logger) : IDisposable
{
    public const int MaxRecentRepositories = 10;

    public const int MaxSavedRepositories = 100;

    private static readonly StringComparer LocalPathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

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

    public Task<UserSettings> SetGitHubAsync(GitHubSettings gitHub, CancellationToken cancellationToken) =>
        UpdateAsync(settings => settings with { GitHub = gitHub }, save: true, cancellationToken);

    /// <summary>Moves the repository to the top of the recent list. A list that cannot be saved is only logged: the repository is open all the same.</summary>
    public async Task AddRecentAsync(string repositoryPath, CancellationToken cancellationToken)
    {
        var key = Normalise(repositoryPath);
        try
        {
            await UpdateAsync(
                settings => settings with
                {
                    RecentRepositories = [key, .. settings.RecentRepositories.Where(path => !Same(path, key)).Take(MaxRecentRepositories - 1)],
                },
                save: true,
                cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogRecentNotSaved(logger, ex);
        }
    }

    public Task<UserSettings> RemoveRecentAsync(string repositoryPath, CancellationToken cancellationToken)
    {
        var key = Normalise(repositoryPath);
        return UpdateAsync(
            settings => settings with { RecentRepositories = [.. settings.RecentRepositories.Where(path => !Same(path, key))] },
            save: true,
            cancellationToken);
    }

    /// <summary>Adds the repository to the end of the saved list; one already saved keeps its place.</summary>
    /// <exception cref="InvalidOperationException">The list is full.</exception>
    public Task<UserSettings> SaveRepositoryAsync(string location, CancellationToken cancellationToken)
    {
        var key = Normalise(location);
        return UpdateAsync(
            settings =>
            {
                if (settings.SavedRepositories.Any(path => Same(path, key)))
                {
                    return settings;
                }

                return settings.SavedRepositories.Count >= MaxSavedRepositories
                    ? throw new InvalidOperationException($"At most {MaxSavedRepositories} repositories can be saved.")
                    : settings with { SavedRepositories = [.. settings.SavedRepositories, key] };
            },
            save: true,
            cancellationToken);
    }

    public Task<UserSettings> RemoveSavedRepositoryAsync(string location, CancellationToken cancellationToken)
    {
        var key = Normalise(location);
        return UpdateAsync(
            settings => settings with { SavedRepositories = [.. settings.SavedRepositories.Where(path => !Same(path, key))] },
            save: true,
            cancellationToken);
    }

    /// <summary>The favourite refs of the repository with this common git directory.</summary>
    public async Task<IReadOnlyList<string>> GetFavouritesAsync(string commonDirectory, CancellationToken cancellationToken)
    {
        var key = Normalise(commonDirectory);
        var settings = await GetAsync(cancellationToken);
        return settings.Favourites.FirstOrDefault(entry => Same(entry.Repository, key))?.Refs ?? [];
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
                    .. settings.Favourites.Where(entry => !Same(entry.Repository, key)),
                    .. refs.Count == 0 ? [] : new[] { new RepositoryFavourites(key, refs) },
                ],
            },
            save: true,
            cancellationToken);
        return refs;
    }

    /// <summary>Whether the user keeps git's default file check in the repository with this common git directory.</summary>
    public async Task<bool> KeepsFileCheckAsync(string commonDirectory, CancellationToken cancellationToken)
    {
        var key = Normalise(commonDirectory);
        var settings = await GetAsync(cancellationToken);
        return settings.KeptFileChecks.Any(entry => Same(entry, key));
    }

    /// <summary>Remembers that the user keeps git's default file check in the repository with this common git directory.</summary>
    public Task KeepFileCheckAsync(string commonDirectory, CancellationToken cancellationToken)
    {
        var key = Normalise(commonDirectory);
        return UpdateAsync(
            settings => settings with { KeptFileChecks = [.. settings.KeptFileChecks.Where(entry => !Same(entry, key)), key] },
            save: true,
            cancellationToken);
    }

    public void Dispose() => _gate.Dispose();

    private async Task<UserSettings> UpdateAsync(Func<UserSettings, UserSettings> change, bool save, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var current = _settings ?? await JsonFile.ReadOrSetAsideAsync<UserSettings>(paths.SettingsFile, damagedFiles, FindInvalid, cancellationToken) ?? new UserSettings();
            var updated = change(current);
            if (save && options.Difftool is null)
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

    /// <summary>A preference out of its range would also refuse every later change, because the preferences are saved together.</summary>
    private static string? FindInvalid(UserSettings settings)
    {
        var problems = new List<ValidationResult>();
        return Validator.TryValidateObject(settings.Preferences, new ValidationContext(settings.Preferences), problems, validateAllProperties: true)
            ? null
            : $"$.{nameof(UserSettings.Preferences)}.{problems[0].MemberNames.First()}";
    }

    private static bool Same(string a, string b) =>
        Core.Ssh.SshLocation.LooksRemote(a) || Core.Ssh.SshLocation.LooksRemote(b)
            ? StringComparer.Ordinal.Equals(a, b)
            : LocalPathComparer.Equals(a, b);

    private static string Normalise(string repositoryPath) =>
        Core.Ssh.SshLocation.TryParse(repositoryPath, out var remote)
            ? remote.ToString()
            : Path.TrimEndingDirectorySeparator(Path.GetFullPath(repositoryPath));

    [LoggerMessage(Level = LogLevel.Warning, Message = "The recent repositories cannot be saved")]
    private static partial void LogRecentNotSaved(ILogger logger, Exception exception);
}
