using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Runtime.Versioning;

namespace NetKitty.Core.Platform;

/// Generic credentials in Windows Credential Manager (advapi32 CredReadW, CredWriteW,
/// CredDeleteW, CredFree). Persisted per user on this machine only, never roaming.
[SupportedOSPlatform("windows")]
public sealed unsafe class CredentialManagerBackend : ICredentialBackend
{
    const uint CredTypeGeneric = 1;
    const uint CredPersistLocalMachine = 2;
    const string UserName = "NetKitty";

    [StructLayout(LayoutKind.Sequential)]
    struct CREDENTIALW
    {
        public uint Flags;
        public uint Type;
        public char* TargetName;
        public char* Comment;
        public FILETIME LastWritten;
        public uint CredentialBlobSize;
        public byte* CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public IntPtr Attributes;
        public char* TargetAlias;
        public char* UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool CredRead(string targetName, uint type, uint flags, out IntPtr credential);

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool CredWrite(CREDENTIALW* credential, uint flags);

    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool CredDelete(string targetName, uint type, uint flags);

    [DllImport("advapi32.dll", EntryPoint = "CredFree")]
    static extern void CredFree(IntPtr buffer);

    public int Read(string target, out byte[]? blob, out DateTime lastWrittenUtc)
    {
        blob = null;
        lastWrittenUtc = default;
        if (!CredRead(target, CredTypeGeneric, 0, out var handle)) return Marshal.GetLastPInvokeError();
        try
        {
            var credential = (CREDENTIALW*)handle;
            blob = credential->CredentialBlobSize == 0
                ? []
                : new ReadOnlySpan<byte>(credential->CredentialBlob, (int)credential->CredentialBlobSize).ToArray();
            var ft = credential->LastWritten;
            lastWrittenUtc = DateTime.FromFileTimeUtc(((long)(uint)ft.dwHighDateTime << 32) | (uint)ft.dwLowDateTime);
            return Win32.Success;
        }
        finally
        {
            CredFree(handle);
        }
    }

    public int Write(string target, byte[] blob)
    {
        if (blob.Length > WindowsSecretStore.MaxCredentialBlob) return Win32.ErrorBadLength;
        fixed (char* targetName = target)
        fixed (char* userName = UserName)
        fixed (byte* data = blob)
        {
            var credential = new CREDENTIALW
            {
                Type = CredTypeGeneric,
                TargetName = targetName,
                CredentialBlobSize = (uint)blob.Length,
                CredentialBlob = data,
                Persist = CredPersistLocalMachine,
                UserName = userName,
            };
            return CredWrite(&credential, 0) ? Win32.Success : Marshal.GetLastPInvokeError();
        }
    }

    public int Delete(string target) =>
        CredDelete(target, CredTypeGeneric, 0) ? Win32.Success : Marshal.GetLastPInvokeError();
}
