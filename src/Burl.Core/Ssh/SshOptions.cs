using System.ComponentModel.DataAnnotations;

namespace Burl.Core.Ssh;

public sealed class SshOptions
{
    public const string SectionName = "Burl:Ssh";

    /// <summary>The OpenSSH client: a name looked up on PATH, or a full path.</summary>
    [Required]
    public string Program { get; set; } = "ssh";

    /// <summary>How long ssh waits for the server to answer (<c>ConnectTimeout</c>).</summary>
    [Range(typeof(TimeSpan), "00:00:01", "00:10:00")]
    public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>
    /// Share one connection per server between git commands (<c>ControlMaster</c>), on Linux only: the Windows OpenSSH
    /// client has no connection sharing.
    /// </summary>
    public bool ShareConnections { get; set; } = !OperatingSystem.IsWindows();

    /// <summary>How long a shared connection stays open after the last command (<c>ControlPersist</c>).</summary>
    [Range(typeof(TimeSpan), "00:00:01", "1.00:00:00")]
    public TimeSpan ConnectionPersist { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>Directory of the shared connections' sockets; empty for <c>$XDG_RUNTIME_DIR/burl-ssh</c>, else a new private temp directory.</summary>
    public string? SocketDirectory { get; set; }
}
