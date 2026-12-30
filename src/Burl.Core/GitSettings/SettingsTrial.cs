using Burl.Core.Git;
using Burl.Core.Parsing;

namespace Burl.Core.GitSettings;

/// <summary>
/// Lets git make a change on a copy of a config file, in Burl's own directory. git itself never writes to the user's file: a
/// change that comes out differently than expected is thrown away with the copy.
/// </summary>
/// <param name="runner">Runs git.</param>
/// <param name="directory">The directory for the copy, which is in no repository.</param>
/// <param name="searchEnd">Where git ends its search for one.</param>
internal sealed class SettingsTrial(IGitRunner runner, string directory, string? searchEnd)
{
    private const int SeveralValues = 5;

    private readonly string _file = Path.Combine(directory, $"{WriteCommandPolicy.SettingsAsidePrefix}{Guid.NewGuid():N}");

    private string FileOption => WriteCommandPolicy.SettingsFile + _file;

    public Task StartAsync(byte[]? content, CancellationToken cancellationToken) => SettingsBackupStore.WritePrivateAsync(_file, content, cancellationToken);

    /// <summary>The settings in the copy, without those of the files that it includes.</summary>
    /// <exception cref="SettingNotChangedException">git cannot read the copy, for example because it wrote in front of a byte order mark.</exception>
    public async Task<IReadOnlyList<ConfigEntry>> ListAsync(CancellationToken cancellationToken)
    {
        try
        {
            var result = await runner.RunAsync(RequestOf([FileOption, "--list", "--show-scope", "--show-origin", "-z"]), cancellationToken);
            return ConfigListParser.Parse(result.StandardOutput.Span);
        }
        catch (GitCommandFailedException failed)
        {
            var reason = failed.StandardError.Trim().Replace($"file {_file}", "the copy", StringComparison.Ordinal);
            throw new SettingNotChangedException($"With this change git could not read the config file any more. It said about a copy with the change: {reason}. Nothing was changed.", failed);
        }
    }

    /// <summary>Writes a setting to the copy, or takes it out.</summary>
    /// <exception cref="SettingNotChangedException">git did not do it.</exception>
    public async Task ApplyAsync(EditableSetting setting, string? value, CancellationToken cancellationToken)
    {
        string[] change = value is null ? ["--unset", setting.Key] : [setting.Key, value];
        try
        {
            await runner.RunAsync(RequestOf([FileOption, .. change]) with { Writes = true }, cancellationToken);
        }
        catch (GitCommandFailedException failed) when (failed.ExitCode == SeveralValues)
        {
            throw SeveralValuesOf(setting, failed);
        }
        catch (GitCommandFailedException failed)
        {
            throw new SettingNotChangedException($"git did not take the change of {setting.Key}: {failed.StandardError.Trim()} Nothing was changed.", failed);
        }
    }

    public Task<byte[]> ReadAsync(CancellationToken cancellationToken) => File.ReadAllBytesAsync(_file, cancellationToken);

    /// <summary>Deletes the copy.</summary>
    public void End() => File.Delete(_file);

    public static SettingNotChangedException SeveralValuesOf(EditableSetting setting, Exception? inner = null) =>
        new($"{setting.Key} is in the file more than once, and Burl does not know which one you mean. Nothing was changed: leave only one of them in the file, then try again.", inner);

    private GitRequest RequestOf(IReadOnlyList<string> arguments) => new(directory, ["config", .. arguments]) { SearchEnd = searchEnd };
}
