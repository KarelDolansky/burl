using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace Burl.Host.GitHub;

/// <summary>The token as a generic credential of the Windows Credential Manager, readable only by the signed-in user.</summary>
[SupportedOSPlatform("windows")]
public sealed partial class WindowsTokenStore(string target = WindowsTokenStore.DefaultTarget) : ITokenStore
{
    public const string DefaultTarget = "Burl/github.com";

    private const uint GenericCredential = 1;
    private const uint PersistLocalMachine = 2;
    private const int ErrorNotFound = 1168;

    public bool IsPersistent => true;

    public unsafe Task<string?> ReadAsync(CancellationToken cancellationToken)
    {
        if (!CredReadW(target, GenericCredential, 0, out var credential))
        {
            var error = Marshal.GetLastPInvokeError();
            return error == ErrorNotFound ? Task.FromResult<string?>(null) : throw Unavailable("read", error);
        }

        try
        {
            var blob = new ReadOnlySpan<byte>(credential->CredentialBlob, (int)credential->CredentialBlobSize);
            return Task.FromResult<string?>(Encoding.UTF8.GetString(blob));
        }
        finally
        {
            CredFree(credential);
        }
    }

    public unsafe Task WriteAsync(string token, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(token);
        var blob = Encoding.UTF8.GetBytes(token);
        fixed (char* name = target)
        fixed (byte* secret = blob)
        {
            var credential = new Credential
            {
                Type = GenericCredential,
                TargetName = name,
                CredentialBlobSize = (uint)blob.Length,
                CredentialBlob = secret,
                Persist = PersistLocalMachine,
            };
            if (!CredWriteW(&credential, 0))
            {
                throw Unavailable("saved", Marshal.GetLastPInvokeError());
            }
        }

        return Task.CompletedTask;
    }

    public Task DeleteAsync(CancellationToken cancellationToken)
    {
        if (!CredDeleteW(target, GenericCredential, 0))
        {
            var error = Marshal.GetLastPInvokeError();
            if (error != ErrorNotFound)
            {
                throw Unavailable("deleted", error);
            }
        }

        return Task.CompletedTask;
    }

    private static TokenStoreUnavailableException Unavailable(string action, int error) =>
        new($"The GitHub token could not be {action} in the Windows Credential Manager.", new Win32Exception(error));

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct Credential
    {
        public uint Flags;
        public uint Type;
        public char* TargetName;
        public char* Comment;
        public uint LastWrittenLow;
        public uint LastWrittenHigh;
        public uint CredentialBlobSize;
        public byte* CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public void* Attributes;
        public char* TargetAlias;
        public char* UserName;
    }

    [LibraryImport("advapi32.dll", EntryPoint = "CredReadW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool CredReadW(string target, uint type, uint flags, out Credential* credential);

    [LibraryImport("advapi32.dll", EntryPoint = "CredWriteW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool CredWriteW(Credential* credential, uint flags);

    [LibraryImport("advapi32.dll", EntryPoint = "CredDeleteW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CredDeleteW(string target, uint type, uint flags);

    [LibraryImport("advapi32.dll", EntryPoint = "CredFree")]
    private static unsafe partial void CredFree(void* buffer);
}
