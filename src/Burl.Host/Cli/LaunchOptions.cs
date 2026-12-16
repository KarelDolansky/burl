namespace Burl.Host.Cli;

/// <summary>Validated command-line options of one launch.</summary>
/// <param name="Browser">Open the default browser instead of the native window.</param>
/// <param name="Port">Fixed port for Kestrel; <c>null</c> picks a random free port.</param>
/// <param name="SmokeTest">Open the UI, wait for the frontend's ready signal, then exit.</param>
public sealed record LaunchOptions(bool Browser, int? Port, bool SmokeTest);
