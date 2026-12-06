using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;

namespace NetKitty.Core.Platform;

/// DPAPI (crypt32 CryptProtectData / CryptUnprotectData) in the CurrentUser scope: only this
/// Windows user, on this machine, can decrypt. P/Invoke rather than the ProtectedData
/// package, which would be one more dependency for two calls.
[SupportedOSPlatform("windows")]
public sealed unsafe class DpapiProtector : ISecretProtector
{
    const uint CryptProtectUiForbidden = 0x1;

    [StructLayout(LayoutKind.Sequential)]
    struct DATA_BLOB
    {
        public uint cbData;
        public byte* pbData;
    }

    [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool CryptProtectData(
        DATA_BLOB* dataIn, string? description, DATA_BLOB* entropy, IntPtr reserved,
        IntPtr prompt, uint flags, DATA_BLOB* dataOut);

    [DllImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool CryptUnprotectData(
        DATA_BLOB* dataIn, IntPtr description, DATA_BLOB* entropy, IntPtr reserved,
        IntPtr prompt, uint flags, DATA_BLOB* dataOut);

    [DllImport("kernel32.dll")]
    static extern IntPtr LocalFree(IntPtr memory);

    public byte[] Protect(byte[] plain, byte[] entropy) => Run(plain, entropy, protect: true);

    public byte[] Unprotect(byte[] cipher, byte[] entropy) => Run(cipher, entropy, protect: false);

    static byte[] Run(byte[] input, byte[] entropy, bool protect)
    {
        fixed (byte* inPtr = input)
        fixed (byte* entropyPtr = entropy)
        {
            var dataIn = new DATA_BLOB { cbData = (uint)input.Length, pbData = inPtr };
            var extra = new DATA_BLOB { cbData = (uint)entropy.Length, pbData = entropyPtr };
            var dataOut = new DATA_BLOB();
            var ok = protect
                ? CryptProtectData(&dataIn, "NetKitty", &extra, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, &dataOut)
                : CryptUnprotectData(&dataIn, IntPtr.Zero, &extra, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, &dataOut);
            if (!ok) throw new CryptographicException(Marshal.GetLastPInvokeError());
            try
            {
                return new ReadOnlySpan<byte>(dataOut.pbData, (int)dataOut.cbData).ToArray();
            }
            finally
            {
                if (!protect) new Span<byte>(dataOut.pbData, (int)dataOut.cbData).Clear();
                LocalFree((IntPtr)dataOut.pbData);
            }
        }
    }
}
