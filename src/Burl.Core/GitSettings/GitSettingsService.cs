using Burl.Core.Content;
using Burl.Core.Git;
using Burl.Core.Parsing;
using Burl.Core.Processes;
using Burl.Core.Repositories;
using Burl.Core.Trust;
using Burl.Core.Writing;

namespace Burl.Core.GitSettings;

/// <summary>
/// Shows the settings of git and changes those on the allowlist (<see cref="EditableSettings"/>). git makes the change on a copy of the
/// config file; only when nothing else is different there does the copy take the place of the file, under the lock that git uses. Then
/// git reads everything once more, and when it finds anything else than expected, the earlier file comes back.
/// </summary>
public sealed class GitSettingsService(IGitRunner runner, GitEnvironment git, ISystemEnvironment environment, RepositoryWriter writer, SettingsBackupStore backups)
{
    /// <summary>The user's settings are read and tried out in Burl's own directory, and git must not find a repository above it.</summary>
    private string? SearchEnd => RepositorySearchEnd.Of(backups.Root, backups.Root);

    /// <summary>The settings for all repositories.</summary>
    public async Task<SettingsOverview> ReadAsync(CancellationToken cancellationToken)
    {
        var version = await VersionAsync(cancellationToken);
        backups.EnsureRoot();
        var file = UserFile(version);
        var entries = await SettingsFile.ReadAllAsync(new BoundedGitRunner(runner, SearchEnd), backups.Root, cancellationToken);
        return Describe(EditableSettings.All(version, environment.IsWindows), file, entries, origin => ShowOrigin(origin, backups.Root, Show));
    }

    /// <summary>The settings as they hold in a repository.</summary>
    public async Task<SettingsOverview> ReadAsync(RepositoryContext repository, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        var settings = EditableSettings.All(repository.Capabilities.Version, environment.IsWindows && !repository.IsRemote).Where(setting => !setting.IsForAllOnly);
        if (repository.IsRemote)
        {
            // The paths of a server mean nothing to this computer, so they stay as git writes them.
            var remote = await SettingsFile.ReadAllAsync(repository.Runner, repository.CommandDirectory, cancellationToken);
            return Describe(settings, file: null, remote, SettingsFile.NameIn);
        }

        var file = FileOf(repository, repository.Runner);
        return Describe(settings, file, await file.ReadAllAsync(cancellationToken), origin => ShowOrigin(origin, repository.CommandDirectory, path => ShowIn(repository, path)));
    }

    /// <summary>Changes settings for all repositories, all of them or none.</summary>
    /// <exception cref="ArgumentException">A value that the setting cannot have.</exception>
    /// <exception cref="SettingNotChangedException">It would change something else too or have no effect, or another program is changing the file.</exception>
    public async Task<SettingsChanged> ChangeAsync(IReadOnlyList<SettingChange> changes, CancellationToken cancellationToken)
    {
        var version = await VersionAsync(cancellationToken);
        var wanted = Check(changes, EditableSettings.All(version, environment.IsWindows));
        return await RunOnUserFileAsync(version, (file, token) => ChangeAsync(file, wanted, token), cancellationToken);
    }

    /// <summary>Changes settings of a repository, all of them or none.</summary>
    /// <inheritdoc cref="ChangeAsync(IReadOnlyList{SettingChange}, CancellationToken)"/>
    /// <exception cref="RepositoryLockedException">Another program is changing the file.</exception>
    public async Task<SettingsChanged> ChangeAsync(RepositoryContext repository, IReadOnlyList<SettingChange> changes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        var wanted = Check(changes, EditableSettings.All(repository.Capabilities.Version, environment.IsWindows).Where(setting => !setting.IsForAllOnly));
        return await writer.RunOnConfigAsync(repository, (bounded, token) => ChangeAsync(FileOf(repository, bounded), wanted, token), cancellationToken);
    }

    /// <summary>Brings the user's config file back as it was before a change.</summary>
    /// <exception cref="SettingsUndoException">The file has changed since, or its copy has expired.</exception>
    /// <exception cref="SettingNotChangedException">Another program is changing the file.</exception>
    public async Task UndoAsync(string id, CancellationToken cancellationToken) =>
        await RunOnUserFileAsync(await VersionAsync(cancellationToken), (file, token) => UndoAsync(file, id, token), cancellationToken);

    /// <summary>Brings the config file of a repository back as it was before a change.</summary>
    /// <inheritdoc cref="UndoAsync(string, CancellationToken)"/>
    /// <exception cref="RepositoryLockedException">Another program is changing the file.</exception>
    public Task UndoAsync(RepositoryContext repository, string id, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        return writer.RunOnConfigAsync(repository, (bounded, token) => UndoAsync(FileOf(repository, bounded), id, token), cancellationToken);
    }

    private async Task<GitVersion> VersionAsync(CancellationToken cancellationToken) => (await git.GetCapabilitiesAsync(cancellationToken)).Version;

    private async Task<T> RunOnUserFileAsync<T>(GitVersion version, Func<SettingsFile, CancellationToken, Task<T>> change, CancellationToken cancellationToken)
    {
        try
        {
            return await writer.RunOnUserConfigAsync(
                token =>
                {
                    backups.EnsureRoot();
                    var file = UserFile(version)
                        ?? throw new SettingNotChangedException("Burl does not know which config file git has for all repositories, because there is no home directory. Nothing was changed.");
                    return change(file, token);
                },
                cancellationToken);
        }
        catch (RepositoryLockedException locked)
        {
            throw new SettingNotChangedException(locked.Message, locked);
        }
    }

    private SettingsFile? UserFile(GitVersion version) =>
        UserConfigFile.Find(environment, version) is { } path
            ? new SettingsFile(path, GitScope.User, backups.Root, new BoundedGitRunner(runner, SearchEnd))
            : null;

    private static SettingsFile FileOf(RepositoryContext repository, IGitRunner runner) =>
        new(Path.Combine(repository.CommonDirectory, "config"), GitScope.Repository, repository.CommandDirectory, runner);

    /// <exception cref="ArgumentException">A setting that Burl does not change here, or one twice.</exception>
    private static List<(EditableSetting Setting, string? Value)> Check(IReadOnlyList<SettingChange> changes, IEnumerable<EditableSetting> settings)
    {
        ArgumentNullException.ThrowIfNull(changes);
        var known = settings.ToDictionary(setting => setting.Name);
        var wanted = new List<(EditableSetting Setting, string? Value)>(changes.Count);
        foreach (var (name, value) in changes)
        {
            if (!known.Remove(name, out var setting))
            {
                throw new ArgumentException($"{name} cannot be changed here, or is there twice.");
            }

            if (value is not null)
            {
                EditableSettings.EnsureValid(setting, value);
            }

            wanted.Add((setting, value));
        }

        return wanted.Count > 0 ? wanted : throw new ArgumentException("There is no setting to change.");
    }

    private async Task<SettingsChanged> ChangeAsync(SettingsFile file, List<(EditableSetting Setting, string? Value)> changes, CancellationToken cancellationToken)
    {
        var before = file.Read();
        var prediction = new SettingsPrediction(file, await file.ReadAllAsync(cancellationToken));
        var (directory, created) = CreateDirectory();
        try
        {
            var trial = new SettingsTrial(runner, directory.FullName, SearchEnd);
            await trial.StartAsync(before, cancellationToken);
            if (!SettingsPrediction.AreSame(prediction.Own, await trial.ListAsync(cancellationToken)))
            {
                throw new SettingNotChangedException($"Burl does not find the settings in '{file.Location}' that git reads there. Another program may be changing the file. Nothing was changed.");
            }

            var isChanged = await TryOutAsync(trial, prediction, changes, cancellationToken);
            foreach (var setting in changes.Where(change => change.Value is not null).Select(change => change.Setting))
            {
                if (prediction.WhatHoldsInsteadOf(setting) is { } other)
                {
                    throw new SettingNotChangedException($"The change would have no effect: git reads '{SettingsFile.NameIn(other.Origin)}' later, and {setting.Key} is '{other.Value}' there. Nothing was changed; change it in that file.");
                }
            }

            if (!isChanged)
            {
                backups.Remove(directory);
                return new SettingsChanged(null, []);
            }

            var after = await trial.ReadAsync(cancellationToken);
            trial.End();
            var backup = await backups.KeepAsync(directory, created, file.Location, before, after, cancellationToken);
            await ReplaceAndCheckAsync(file, prediction, before, after, backup.HadFile ? backups.CopyOf(backup) : null, cancellationToken);
            return new SettingsChanged(backup.Id, ConfigComments.LostBetween(before, after));
        }
        catch
        {
            // Should the earlier file not be back, its copy is the only one.
            if (IsStill(file, before))
            {
                backups.Remove(directory);
            }

            throw;
        }
    }

    private (DirectoryInfo Directory, DateTimeOffset Created) CreateDirectory()
    {
        try
        {
            return backups.Create();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new SettingNotChangedException($"Burl cannot keep a copy of the config file in '{backups.Root}': {exception.Message} Nothing was changed.", exception);
        }
    }

    /// <returns>Whether anything is different.</returns>
    private static async Task<bool> TryOutAsync(SettingsTrial trial, SettingsPrediction prediction, List<(EditableSetting Setting, string? Value)> changes, CancellationToken cancellationToken)
    {
        var isChanged = false;
        foreach (var (setting, value) in changes)
        {
            var current = prediction.Own.Where(entry => entry.Key == setting.ListedKey).ToList();
            if (current.Count > 1)
            {
                throw SettingsTrial.SeveralValuesOf(setting);
            }

            if (value is null ? current.Count == 0 : current is [{ Value: { } same }] && same == value)
            {
                continue;
            }

            await trial.ApplyAsync(setting, value, cancellationToken);
            if (!prediction.Apply(setting, value, await trial.ListAsync(cancellationToken)))
            {
                throw new SettingNotChangedException($"With the change of {setting.Key} git would read other settings differently too. Nothing was changed.");
            }

            isChanged = true;
        }

        return isChanged;
    }

    /// <summary>Replaces the file, lets git read everything again, and brings the earlier file back when that is not what was expected.</summary>
    /// <exception cref="SettingsNotPutBackException">The earlier file could not come back.</exception>
    private static async Task ReplaceAndCheckAsync(SettingsFile file, SettingsPrediction prediction, byte[]? before, byte[] after, string? copy, CancellationToken cancellationToken)
    {
        Exception? failure = null;
        try
        {
            await WriteAsync(file, () => LockedFile.ReplaceAsync(file.Location, after, () => EnsureIsStill(file, before), cancellationToken));
            if (SettingsPrediction.AreSame(prediction.Entries, await file.ReadAllAsync(cancellationToken)))
            {
                return;
            }
        }
        catch (Exception exception) when (!IsStill(file, before) && !(exception is SettingNotChangedException && IsOfAnotherProgram(file, before, after)))
        {
            // The new file is there, but the disk did not confirm it, or git could not read it.
            failure = exception;
        }

        var reason = failure is null ? "git did not read the settings as expected after the change." : $"The change could not be checked: {failure.Message}";
        try
        {
            await PutBackAsync(file, before, after, cancellationToken);
        }
        catch (Exception exception) when (!IsStill(file, before) && !IsOfAnotherProgram(file, before, after))
        {
            throw new SettingsNotPutBackException(reason, file.Location, copy, exception);
        }

        throw new SettingNotChangedException($"{reason} The file '{file.Location}' is as it was before.", failure);
    }

    private async Task<bool> UndoAsync(SettingsFile file, string id, CancellationToken cancellationToken)
    {
        if (await backups.FindAsync(id, cancellationToken) is not { } backup || !file.IsAt(backup.File))
        {
            throw new SettingsUndoException("The earlier config file is not kept any more.");
        }

        var now = file.Read();
        if (now is null || ContentHash.Of(now) != backup.After)
        {
            throw new SettingsUndoException($"'{file.Location}' has changed since, so Burl leaves it as it is.");
        }

        await PutBackAsync(file, backup.HadFile ? await backups.ReadAsync(backup, cancellationToken) : null, now, cancellationToken);
        return true;
    }

    private static Task PutBackAsync(SettingsFile file, byte[]? before, byte[] after, CancellationToken cancellationToken) => WriteAsync(file, () => before is null
        ? LockedFile.DeleteAsync(file.Location, () => EnsureIsStill(file, after), cancellationToken)
        : LockedFile.ReplaceAsync(file.Location, before, () => EnsureIsStill(file, after), cancellationToken));

    private static async Task WriteAsync(SettingsFile file, Func<Task> write)
    {
        try
        {
            await write();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new SettingNotChangedException($"'{file.Location}' cannot be written: {exception.Message}", exception);
        }
    }

    private static void EnsureIsStill(SettingsFile file, byte[]? content)
    {
        if (!HasContent(file, content))
        {
            throw new SettingNotChangedException($"Another program has just changed '{file.Location}', so Burl leaves it as it is now. Look at the settings again.");
        }
    }

    private static bool IsStill(SettingsFile file, byte[]? content)
    {
        try
        {
            return HasContent(file, content);
        }
        catch (SettingNotChangedException)
        {
            return false;
        }
    }

    /// <summary>Whether the file can be read, and has neither of the two contents.</summary>
    private static bool IsOfAnotherProgram(SettingsFile file, byte[]? before, byte[] after)
    {
        try
        {
            return !HasContent(file, before) && !HasContent(file, after);
        }
        catch (SettingNotChangedException)
        {
            return false;
        }
    }

    private static bool HasContent(SettingsFile file, byte[]? content) =>
        file.Read() is { } now ? content is not null && now.AsSpan().SequenceEqual(content) : content is null;

    private static SettingsOverview Describe(IEnumerable<EditableSetting> settings, SettingsFile? file, IReadOnlyList<ConfigEntry> entries, Func<string, string?> fileOf)
    {
        return new SettingsOverview(
            file is null ? null : fileOf(file.Origin),
            [.. settings.Select(StateOf)],
            SettingsListing.Of(entries, fileOf));

        EditableSettingState StateOf(EditableSetting setting)
        {
            var values = entries.Where(entry => entry.Key == setting.ListedKey).ToList();
            var others = values.Where(entry => file?.Contains(entry) != true).ToList();
            return new EditableSettingState(
                setting.Name,
                setting.Key,
                setting.Choices,
                ValueOf(setting, values.LastOrDefault()),
                others.Count < values.Count ? ValueOf(setting, others.LastOrDefault()) : null,
                values.Count > 0 && file?.Contains(values[^1]) == true);
        }

        SettingValue ValueOf(EditableSetting setting, ConfigEntry? entry) => entry is null
            ? new SettingValue(setting.Default, SettingOrigin.Default, null)
            : new SettingValue(EditableSettings.Normalize(setting, entry.Value), SettingsListing.OriginOf(entry), fileOf(entry.Origin));
    }

    private static string? ShowOrigin(string origin, string workingDirectory, Func<string, string> show) =>
        SettingsFile.PathOf(origin, workingDirectory) is { } file ? show(file) : null;

    private string Show(string file) =>
        UserConfigFile.HomeOf(environment) is { } home && Below(home, file) is { } relative ? Path.Combine("~", relative) : file;

    private string ShowIn(RepositoryContext repository, string file) => Below(repository.CommandDirectory, file) ?? Show(file);

    /// <returns><see langword="null"/> when the file is not below the directory.</returns>
    private static string? Below(string directory, string file)
    {
        var relative = Path.GetRelativePath(directory, file);
        return relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) || Path.IsPathFullyQualified(relative) ? null : relative;
    }
}
