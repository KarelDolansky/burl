using System.Text;

namespace Burl.Core.Git;

/// <summary>Detects the git of a machine once and checks the minimum version.</summary>
public sealed class GitEnvironment
{
    private readonly IGitRunner _runner;
    private readonly string _workingDirectory;
    private readonly Lock _lock = new();
    private Task<GitCapabilities>? _detection;

    public GitEnvironment(IGitRunner runner)
        : this(runner, Path.GetTempPath())
    {
    }

    /// <param name="runner">Runs git on the machine to detect.</param>
    /// <param name="workingDirectory">An existing directory on that machine.</param>
    public GitEnvironment(IGitRunner runner, string workingDirectory)
    {
        _runner = runner;
        _workingDirectory = workingDirectory;
    }

    /// <summary>
    /// Detects git on first use and caches the result. A failed detection is retried on the next call, so installing
    /// git does not need a restart. A caller's cancellation only stops its own wait, not the shared detection.
    /// </summary>
    /// <exception cref="GitUnavailableException">git is missing, unrecognised or older than <see cref="GitVersion.Minimum"/>.</exception>
    public Task<GitCapabilities> GetCapabilitiesAsync(CancellationToken cancellationToken)
    {
        Task<GitCapabilities> detection;
        lock (_lock)
        {
            if (_detection is null || _detection.IsFaulted || _detection.IsCanceled)
            {
                _detection = DetectAsync(CancellationToken.None);
            }

            detection = _detection;
        }

        return detection.WaitAsync(cancellationToken);
    }

    private async Task<GitCapabilities> DetectAsync(CancellationToken cancellationToken)
    {
        var result = await _runner.RunAsync(new GitRequest(_workingDirectory, "version"), cancellationToken);
        var output = Encoding.UTF8.GetString(result.StandardOutput.Span).Trim();

        if (!GitVersion.TryParse(output, out var version))
        {
            throw new GitUnavailableException($"Cannot recognise the git version from '{output}'.");
        }

        if (version < GitVersion.Minimum)
        {
            throw new GitUnavailableException(
                $"git {version} is too old. Burl needs git {GitVersion.Minimum} or newer.");
        }

        return new GitCapabilities(version);
    }
}
