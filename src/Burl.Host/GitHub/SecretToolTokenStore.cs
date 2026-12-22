namespace Burl.Host.GitHub;

/// <summary>
/// The token in the freedesktop Secret Service (GNOME Keyring, KWallet) through <c>secret-tool</c>. The secret goes
/// through standard input only, never on the command line where other users could read it.
/// </summary>
public sealed class SecretToolTokenStore(IToolRunner tools) : ITokenStore
{
    public const string Program = "secret-tool";

    private static readonly string[] Attributes = ["service", "burl", "account", "github.com"];

    public bool IsPersistent => true;

    public async Task<string?> ReadAsync(CancellationToken cancellationToken)
    {
        var result = await RunAsync(["lookup", .. Attributes], input: null, cancellationToken);
        if (result.ExitCode == 0)
        {
            return result.Output.Length == 0 ? null : result.Output;
        }

        return string.IsNullOrWhiteSpace(result.Error) ? null : throw Unavailable("read", result);
    }

    public async Task WriteAsync(string token, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(token);
        var result = await RunAsync(["store", "--label=Burl: GitHub sign-in", .. Attributes], token, cancellationToken);
        if (result.ExitCode != 0)
        {
            throw Unavailable("saved", result);
        }
    }

    public async Task DeleteAsync(CancellationToken cancellationToken)
    {
        var result = await RunAsync(["clear", .. Attributes], input: null, cancellationToken);
        if (result.ExitCode != 0 && !string.IsNullOrWhiteSpace(result.Error))
        {
            throw Unavailable("deleted", result);
        }
    }

    private async Task<ToolResult> RunAsync(IReadOnlyList<string> arguments, string? input, CancellationToken cancellationToken)
    {
        try
        {
            return await tools.RunAsync(Program, arguments, input, cancellationToken);
        }
        catch (Exception e) when (e is ToolUnavailableException or TimeoutException)
        {
            throw new TokenStoreUnavailableException("The system keyring cannot be reached through secret-tool.", e);
        }
    }

    private static TokenStoreUnavailableException Unavailable(string action, ToolResult result) =>
        new($"The GitHub token could not be {action} in the system keyring: {result.Error.Trim()}");
}
