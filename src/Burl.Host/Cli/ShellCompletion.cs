namespace Burl.Host.Cli;

/// <summary>Shell completion scripts, embedded in the executable and printed by <c>burl completion &lt;shell&gt;</c>.</summary>
public static class ShellCompletion
{
    private static readonly Dictionary<string, string> ResourceNames = new(StringComparer.Ordinal)
    {
        ["zsh"] = "Burl.Host.Cli.Completion.burl.zsh",
        ["bash"] = "Burl.Host.Cli.Completion.burl.bash",
        ["powershell"] = "Burl.Host.Cli.Completion.burl.ps1",
    };

    /// <summary>Shell names accepted by <c>burl completion</c>.</summary>
    public static IReadOnlyList<string> Shells { get; } = ["zsh", "bash", "powershell"];

    /// <summary>The completion script for <paramref name="shell"/>, one of <see cref="Shells"/>.</summary>
    public static string Script(string shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
        if (!ResourceNames.TryGetValue(shell, out var resourceName))
        {
            throw new ArgumentOutOfRangeException(nameof(shell), shell, $"Unknown shell. Supported: {string.Join(", ", Shells)}.");
        }

        using var stream = typeof(ShellCompletion).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"The completion script resource '{resourceName}' is missing from the build.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
