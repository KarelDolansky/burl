namespace Burl.Core.Processes;

/// <summary>The parts of the operating system that finding programs reads, replaceable in tests.</summary>
public interface ISystemEnvironment
{
    bool IsWindows { get; }

    string? GetVariable(string name);
}

/// <summary>The environment of the running process.</summary>
public sealed class ProcessSystemEnvironment : ISystemEnvironment
{
    public bool IsWindows => OperatingSystem.IsWindows();

    public string? GetVariable(string name) => Environment.GetEnvironmentVariable(name);
}
