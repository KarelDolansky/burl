using System.Runtime.Versioning;
using System.Text;

namespace Burl.Host.Integration;

/// <summary>
/// <c>burl --integrate</c> / <c>--unintegrate</c> for the AppImage (plan 3.1): a <c>burl</c> command in
/// <c>~/.local/bin</c>, a menu entry with icon that also opens folders, and "Open in Burl" for Nautilus and Dolphin.
/// Every file points at the AppImage, which updates itself in place.
/// </summary>
[SupportedOSPlatform("linux")]
internal sealed class LinuxDesktopIntegration(string appImage, string binDirectory, string dataHome, string icon)
{
    internal const string Id = "burl";

    /// <summary>The integration of the running AppImage (<c>$APPIMAGE</c>) for the current user.</summary>
    /// <exception cref="InvalidOperationException">Burl does not run from an AppImage.</exception>
    public static LinuxDesktopIntegration ForCurrentUser()
    {
        var appImage = Environment.GetEnvironmentVariable("APPIMAGE");
        if (string.IsNullOrEmpty(appImage) || !File.Exists(appImage))
        {
            throw new InvalidOperationException("--integrate and --unintegrate work only for the installed Burl AppImage.");
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var dataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } configured && Path.IsPathRooted(configured)
            ? configured
            : Path.Combine(home, ".local", "share");
        return new LinuxDesktopIntegration(appImage, Path.Combine(home, ".local", "bin"), dataHome, Path.Combine(Shell.AppIcon.Directory, "burl-256.png"));
    }

    internal string CommandLink => Path.Combine(binDirectory, Id);

    internal string IconFile => Path.Combine(dataHome, "icons", "hicolor", "256x256", "apps", Id + ".png");

    internal string DesktopFile => Path.Combine(dataHome, "applications", Id + ".desktop");

    internal string NautilusScript => Path.Combine(dataHome, "nautilus", "scripts", "Open in Burl");

    internal string DolphinServiceMenu => Path.Combine(dataHome, "kio", "servicemenus", Id + ".desktop");

    /// <returns>The files written, for the user.</returns>
    public IReadOnlyList<string> Install()
    {
        if (IsOwnCommandLink())
        {
            File.Delete(CommandLink);
        }
        else if (Path.Exists(CommandLink) || new FileInfo(CommandLink).LinkTarget is not null)
        {
            throw new InvalidOperationException($"{CommandLink} exists and was not created by Burl; remove it first.");
        }

        Directory.CreateDirectory(binDirectory);
        File.CreateSymbolicLink(CommandLink, appImage);

        Write(IconFile, File.ReadAllBytes(icon), executable: false);
        var exec = ExecLine(appImage);
        Write(DesktopFile, Encoding.UTF8.GetBytes(
            $"""
            [Desktop Entry]
            Type=Application
            Name=Burl
            Comment=Fast Git repository viewer
            {exec}
            Icon={Id}
            Terminal=false
            Categories=Development;RevisionControl;
            MimeType=inode/directory;

            """), executable: false);
        Write(NautilusScript, Encoding.UTF8.GetBytes(
            $$"""
            #!/bin/sh
            exec {{ShellQuote(appImage)}} "${1:-.}"

            """), executable: true);
        Write(DolphinServiceMenu, Encoding.UTF8.GetBytes(
            $"""
            [Desktop Entry]
            Type=Service
            MimeType=inode/directory;
            Actions=openInBurl;

            [Desktop Action openInBurl]
            Name=Open in Burl
            Icon={Id}
            {exec}

            """), executable: true);
        return [CommandLink, IconFile, DesktopFile, NautilusScript, DolphinServiceMenu];
    }

    /// <returns>The files removed.</returns>
    public IReadOnlyList<string> Uninstall()
    {
        var removed = new List<string>();
        if (IsOwnCommandLink())
        {
            File.Delete(CommandLink);
            removed.Add(CommandLink);
        }

        foreach (var file in new[] { IconFile, DesktopFile, NautilusScript, DolphinServiceMenu })
        {
            if (File.Exists(file))
            {
                File.Delete(file);
                removed.Add(file);
            }
        }

        return removed;
    }

    /// <summary>
    /// The command is a link to this AppImage, or to the one the menu entry starts: the AppImage was moved or renamed
    /// since Burl wrote both.
    /// </summary>
    private bool IsOwnCommandLink() =>
        new FileInfo(CommandLink).LinkTarget is { } target
        && (target == appImage || (File.Exists(DesktopFile) && File.ReadLines(DesktopFile).Contains(ExecLine(target))));

    private static string ExecLine(string program) => $"Exec={DesktopEntryExec(program)} %f";

    /// <summary>
    /// A program path for the <c>Exec</c> key: quoted and escaped twice, with <c>%</c> doubled because it starts a field
    /// code, as the Desktop Entry spec requires.
    /// </summary>
    internal static string DesktopEntryExec(string path)
    {
        var quoted = new StringBuilder("\"");
        foreach (var character in path)
        {
            if (character is '"' or '`' or '$' or '\\')
            {
                quoted.Append('\\');
            }
            else if (character is '%')
            {
                quoted.Append('%');
            }

            quoted.Append(character);
        }

        quoted.Append('"');
        return quoted.ToString().Replace("\\", "\\\\", StringComparison.Ordinal);
    }

    internal static string ShellQuote(string value) => "'" + value.Replace("'", "'\\''", StringComparison.Ordinal) + "'";

    private static void Write(string path, byte[] content, bool executable)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
        File.SetUnixFileMode(path, executable
            ? UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute
            : UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
    }
}
