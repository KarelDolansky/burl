using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace Burl.Host.Integration;

/// <summary>
/// Install and uninstall hooks on Windows (plan 3.1): the directory of <c>burl.exe</c> on the user <c>PATH</c> and
/// "Open in Burl" in the context menu of folders and folder backgrounds, all under the current user's registry.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed partial class WindowsIntegration(RegistryKey currentUser, Action environmentChanged)
{
    internal const string MenuKeyName = "Burl";
    internal const string MenuText = "Open in Burl";

    internal static readonly string[] MenuParents =
    [
        @"Software\Classes\Directory\shell",
        @"Software\Classes\Directory\Background\shell",
    ];

    private const string EnvironmentKey = "Environment";
    private const string PathValue = "Path";

    /// <summary>The integration of the real user, announcing <c>PATH</c> changes to running programs.</summary>
    public static WindowsIntegration ForCurrentUser() => new(Registry.CurrentUser, BroadcastEnvironmentChange);

    public void Install(string executable)
    {
        ArgumentException.ThrowIfNullOrEmpty(executable);
        EditPath(list => PathList.Add(list, Path.GetDirectoryName(executable)!));
        foreach (var parent in MenuParents)
        {
            using var menu = currentUser.CreateSubKey($@"{parent}\{MenuKeyName}");
            menu.SetValue(string.Empty, MenuText);
            menu.SetValue("Icon", $"\"{executable}\"");
            using var command = menu.CreateSubKey("command");
            command.SetValue(string.Empty, $"\"{executable}\" \"%V\"");
        }
    }

    public void Uninstall(string executable)
    {
        ArgumentException.ThrowIfNullOrEmpty(executable);
        EditPath(list => PathList.Remove(list, Path.GetDirectoryName(executable)!));
        foreach (var parent in MenuParents)
        {
            using var key = currentUser.OpenSubKey(parent, writable: true);
            key?.DeleteSubKeyTree(MenuKeyName, throwOnMissingSubKey: false);
        }
    }

    /// <summary>Rewrites the user <c>PATH</c> with its own value kind, so <c>%VARIABLES%</c> in it stay unexpanded.</summary>
    private void EditPath(Func<string?, string> edit)
    {
        using var environment = currentUser.CreateSubKey(EnvironmentKey);
        var current = environment.GetValue(PathValue, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        var updated = edit(current);
        if (updated == (current ?? string.Empty))
        {
            return;
        }

        var kind = current is null ? RegistryValueKind.ExpandString : environment.GetValueKind(PathValue);
        environment.SetValue(PathValue, updated, kind);
        environmentChanged();
    }

    /// <summary>Tells running programs (Explorer, new terminals) that the user environment changed.</summary>
    private static void BroadcastEnvironmentChange() =>
        SendMessageTimeout(HwndBroadcast, WmSettingChange, 0, EnvironmentKey, SmtoAbortIfHung, 5000, out _);

    private const nint HwndBroadcast = 0xffff;
    private const uint WmSettingChange = 0x001A;
    private const uint SmtoAbortIfHung = 0x0002;

    [LibraryImport("user32.dll", EntryPoint = "SendMessageTimeoutW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint SendMessageTimeout(
        nint window, uint message, nuint wParam, string lParam, uint flags, uint timeout, out nuint result);
}
