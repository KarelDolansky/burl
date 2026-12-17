namespace Burl.Host.Editor;

/// <summary>The parts of the operating system that editor resolution reads, replaceable in tests.</summary>
public interface ISystemEnvironment
{
    bool IsWindows { get; }

    string? GetVariable(string name);
}

internal sealed class ProcessSystemEnvironment : ISystemEnvironment
{
    public bool IsWindows => OperatingSystem.IsWindows();

    public string? GetVariable(string name) => Environment.GetEnvironmentVariable(name);
}
