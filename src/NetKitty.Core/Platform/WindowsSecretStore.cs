using System.Security.Cryptography;
using System.Text;
using NetKitty.Core.Ffi;

namespace NetKitty.Core.Platform;

/// The Credential Manager calls the store makes, so that tests can run it on any OS.
/// Each returns a Win32 error code: 0 on success, <see cref="Win32.ErrorNotFound"/> when
/// there is no such credential.
public interface ICredentialBackend
{
    /// The blob and when the credential was last written (UTC).
    int Read(string target, out byte[]? blob, out DateTime lastWrittenUtc);
    int Write(string target, byte[] blob);
    int Delete(string target);
}

/// Encrypts values for this Windows user (DPAPI, CurrentUser scope). `entropy` binds a
/// ciphertext to its key, so that one secret's file cannot stand in for another's.
public interface ISecretProtector
{
    byte[] Protect(byte[] plain, byte[] entropy);
    byte[] Unprotect(byte[] cipher, byte[] entropy);
}

public static class Win32
{
    public const int Success = 0;
    public const int ErrorNotFound = 1168;
    public const int ErrorNoSuchLogonSession = 1312;
    public const int ErrorInvalidParameter = 87;
    public const int ErrorBadLength = 24;
}

/// `SecretStore` for Windows.
///
/// Values up to <see cref="MaxCredentialBlob"/> bytes are generic credentials in Windows
/// Credential Manager, named `NetKitty/&lt;key&gt;`. Larger ones (a big private key, say) do not
/// fit there, and go to DPAPI-encrypted files, `&lt;data dir&gt;/secrets/&lt;sha256(key)&gt;.bin`,
/// readable only by this Windows user. There is no plain-text fallback anywhere.
///
/// When both places hold a key, the one written last wins (the credential on a tie). The
/// writes are ordered so that a crash half-way never brings back an old or deleted value:
/// - a small value is written to Credential Manager, then the file is removed;
/// - a large value is written to its file, then the credential is removed;
/// - delete removes the file, then the credential.
///
/// A logon without a credential set (an ssh session with key auth, a service) gets
/// ERROR_NO_SUCH_LOGON_SESSION from Credential Manager. Small values then go to DPAPI files
/// too, and reads look in both places, so a value written either way is found. What such a
/// session cannot do is delete a credential written from the desktop: it removes the file
/// and leaves the credential, which it cannot see.
///
/// Errors say what failed and the Win32 code, never the key's name or any secret.
public sealed class WindowsSecretStore : SecretStore
{
    /// CRED_MAX_CREDENTIAL_BLOB_SIZE: 5 * 512 bytes.
    public const int MaxCredentialBlob = 5 * 512;

    /// The credential namespace for the app's real data folder.
    public const string DefaultNamespace = "NetKitty";

    readonly ICredentialBackend credentials;
    readonly ISecretProtector protector;
    readonly string secretsDirectory;
    readonly string targetNamespace;
    readonly object gate = new();

    public WindowsSecretStore(
        string dataDirectory, ICredentialBackend credentials, ISecretProtector protector,
        string targetNamespace = DefaultNamespace)
    {
        this.credentials = credentials;
        this.protector = protector;
        this.targetNamespace = targetNamespace;
        secretsDirectory = Path.Combine(dataDirectory, "secrets");
    }

    public string SecretsDirectory => secretsDirectory;

    /// The credential's target name for a key.
    public string TargetFor(string key) => $"{targetNamespace}/{key}";

    /// The DPAPI file for a key. Hashed, so that key names (which carry e-mail addresses)
    /// do not show in the file system.
    public string FileFor(string key) =>
        Path.Combine(secretsDirectory, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key))) + ".bin");

    static byte[] EntropyFor(string key) => Encoding.UTF8.GetBytes("NetKitty secret v1/" + key);

    /// A namespace of its own for an isolated data folder (`NETKITTY_DATA_DIR`), so that
    /// tests and live runs never read or overwrite the real app's credentials.
    public static string NamespaceFor(string dataDirectory, string defaultDataDirectory)
    {
        static string Normal(string p) =>
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(p)).ToLowerInvariant();
        var dir = Normal(dataDirectory);
        if (dir == Normal(defaultDataDirectory)) return DefaultNamespace;
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(dir)))[..12];
        return $"{DefaultNamespace}-{hash}";
    }

    public byte[]? Get(string key)
    {
        lock (gate)
        {
            var status = credentials.Read(TargetFor(key), out var blob, out var credentialWritten);
            if (status != Win32.Success && status != Win32.ErrorNotFound && status != Win32.ErrorNoSuchLogonSession)
                throw Failure("reading from Credential Manager", status);
            var hasCredential = status == Win32.Success;

            var file = FileFor(key);
            byte[] cipher;
            try
            {
                if (!File.Exists(file)) return hasCredential ? blob ?? [] : null;
                if (hasCredential && File.GetLastWriteTimeUtc(file) <= credentialWritten) return blob ?? [];
                cipher = File.ReadAllBytes(file);
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
            {
                return hasCredential ? blob ?? [] : null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw Failure("reading a protected secret file", e);
            }
            try
            {
                return protector.Unprotect(cipher, EntropyFor(key));
            }
            catch (Exception e) when (e is not CoreException)
            {
                throw Failure("decrypting a protected secret file", e);
            }
        }
    }

    public void Set(string key, byte[] value)
    {
        lock (gate)
        {
            if (value.Length <= MaxCredentialBlob)
            {
                var status = credentials.Write(TargetFor(key), value);
                if (status == Win32.Success)
                {
                    DeleteFile(key);
                    return;
                }
                if (status != Win32.ErrorNoSuchLogonSession) throw Failure("writing to Credential Manager", status);
                // No Credential Manager in this logon: the file is the only place.
            }
            WriteFile(key, value);
            DeleteCredential(key, "replacing a Credential Manager item");
        }
    }

    public void Delete(string key)
    {
        lock (gate)
        {
            DeleteFile(key);
            DeleteCredential(key, "deleting from Credential Manager");
        }
    }

    /// A logon without Credential Manager has no credential it could see, so there is
    /// nothing for it to delete.
    void DeleteCredential(string key, string action)
    {
        var status = credentials.Delete(TargetFor(key));
        if (status != Win32.Success && status != Win32.ErrorNotFound && status != Win32.ErrorNoSuchLogonSession)
            throw Failure(action, status);
    }

    void WriteFile(string key, byte[] value)
    {
        byte[] cipher;
        try
        {
            cipher = protector.Protect(value, EntropyFor(key));
        }
        catch (Exception e) when (e is not CoreException)
        {
            throw Failure("encrypting a secret", e);
        }
        var file = FileFor(key);
        var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(secretsDirectory);
            File.WriteAllBytes(temp, cipher);
            File.Move(temp, file, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(temp); } catch (Exception) { /* best effort */ }
            throw Failure("writing a protected secret file", e);
        }
    }

    void DeleteFile(string key)
    {
        try
        {
            File.Delete(FileFor(key));
        }
        catch (DirectoryNotFoundException) { }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw Failure("deleting a protected secret file", e);
        }
    }

    /// Carries the action and the Win32 code, never the key or the value.
    static CoreException Failure(string action, int status) =>
        new CoreException.SecretStore($"{action} failed ({status})");

    /// Exception messages can carry paths; keep only the type and the HRESULT.
    static CoreException Failure(string action, Exception e) =>
        new CoreException.SecretStore($"{action} failed ({e.GetType().Name}, 0x{e.HResult:X8})");
}
