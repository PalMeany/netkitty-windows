using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using NetKitty.Core.Ffi;
using NetKitty.Core.Platform;
using Xunit;

namespace NetKitty.Tests.Platform;

/// Credential Manager stand-in: a dictionary, with a status to fail the next calls with.
sealed class FakeCredentials : ICredentialBackend
{
    public readonly ConcurrentDictionary<string, byte[]> Items = new();
    public int? ReadStatus, WriteStatus, DeleteStatus;

    public int Read(string target, out byte[]? blob)
    {
        blob = null;
        if (ReadStatus is { } s) return s;
        if (!Items.TryGetValue(target, out var v)) return Win32.ErrorNotFound;
        blob = v.ToArray();
        return Win32.Success;
    }

    public int Write(string target, byte[] blob)
    {
        if (WriteStatus is { } s) return s;
        if (blob.Length > WindowsSecretStore.MaxCredentialBlob) return Win32.ErrorBadLength;
        Items[target] = blob.ToArray();
        return Win32.Success;
    }

    public int Delete(string target)
    {
        if (DeleteStatus is { } s) return s;
        return Items.TryRemove(target, out _) ? Win32.Success : Win32.ErrorNotFound;
    }
}

/// DPAPI stand-in: XOR with a pad derived from the entropy, plus a MAC, so that the wrong
/// entropy fails as DPAPI does and the file never holds the plain value.
sealed class FakeProtector : ISecretProtector
{
    static byte[] Pad(byte[] entropy, int length)
    {
        var pad = new byte[length];
        var block = SHA256.HashData(entropy);
        for (var i = 0; i < length; i++) pad[i] = (byte)(block[i % block.Length] ^ (i * 31));
        return pad;
    }

    public byte[] Protect(byte[] plain, byte[] entropy)
    {
        var pad = Pad(entropy, plain.Length);
        var body = plain.Select((b, i) => (byte)(b ^ pad[i])).ToArray();
        return [.. HMACSHA256.HashData(entropy, body), .. body];
    }

    public byte[] Unprotect(byte[] cipher, byte[] entropy)
    {
        var mac = cipher[..32];
        var body = cipher[32..];
        if (!HMACSHA256.HashData(entropy, body).SequenceEqual(mac))
            throw new CryptographicException("The data is invalid.");
        var pad = Pad(entropy, body.Length);
        return body.Select((b, i) => (byte)(b ^ pad[i])).ToArray();
    }
}

public class WindowsSecretStoreTests : IDisposable
{
    readonly string dir = Directory.CreateTempSubdirectory("nk-secrets-").FullName;
    readonly FakeCredentials credentials = new();

    public void Dispose() => Directory.Delete(dir, true);

    WindowsSecretStore Store() => new(dir, credentials, new FakeProtector());

    static byte[] Bytes(int length, byte seed = 7) =>
        Enumerable.Range(0, length).Select(i => (byte)(i * 13 + seed)).ToArray();

    [Fact]
    public void SmallValuesGoToCredentialManager()
    {
        var store = Store();
        store.Set("account_key", [1, 2, 3]);
        Assert.Equal([1, 2, 3], credentials.Items["NetKitty/account_key"]);
        Assert.False(File.Exists(store.FileFor("account_key")));
        Assert.Equal([1, 2, 3], store.Get("account_key"));
    }

    [Fact]
    public void MissingKeysReadAsNullAndDeleteQuietly()
    {
        var store = Store();
        Assert.Null(store.Get("refresh_token"));
        store.Delete("refresh_token");
        Assert.Null(store.Get("refresh_token"));
    }

    [Fact]
    public void AnEmptyValueRoundTrips()
    {
        var store = Store();
        store.Set("access_token", []);
        Assert.Equal([], store.Get("access_token")!);
    }

    [Fact]
    public void TheCredentialLimitIsInclusive()
    {
        var store = Store();
        store.Set("k", Bytes(WindowsSecretStore.MaxCredentialBlob));
        Assert.True(credentials.Items.ContainsKey("NetKitty/k"));
        Assert.False(File.Exists(store.FileFor("k")));
    }

    [Fact]
    public void LargeValuesGoToAnEncryptedFile()
    {
        var store = Store();
        var big = Bytes(WindowsSecretStore.MaxCredentialBlob + 1);
        store.Set("secret_key.a@example.com", big);
        Assert.Empty(credentials.Items);
        var file = store.FileFor("secret_key.a@example.com");
        Assert.True(File.Exists(file));
        Assert.Equal(Path.Combine(dir, "secrets"), Path.GetDirectoryName(file));
        Assert.NotEqual(big, File.ReadAllBytes(file)[32..]);
        Assert.Equal(big, store.Get("secret_key.a@example.com")!);
        Assert.Empty(Directory.GetFiles(store.SecretsDirectory, "*.tmp"));
    }

    [Fact]
    public void FileNamesAreTheKeysSha256()
    {
        var store = Store();
        var expected = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("secret_key.a@example.com")));
        Assert.Equal(expected + ".bin", Path.GetFileName(store.FileFor("secret_key.a@example.com")));
        Assert.DoesNotContain("example", store.FileFor("secret_key.a@example.com"));
    }

    [Fact]
    public void GrowingAValueMovesItToAFileAndShrinkingMovesItBack()
    {
        var store = Store();
        store.Set("k", [1]);
        store.Set("k", Bytes(4000));
        Assert.False(credentials.Items.ContainsKey("NetKitty/k"));
        Assert.Equal(Bytes(4000), store.Get("k"));

        store.Set("k", [2]);
        Assert.False(File.Exists(store.FileFor("k")));
        Assert.Equal([2], store.Get("k"));
    }

    [Fact]
    public void OverwritingReplacesTheValue()
    {
        var store = Store();
        store.Set("refresh_token", [1]);
        store.Set("refresh_token", [2]);
        Assert.Equal([2], store.Get("refresh_token"));
        store.Set("big", Bytes(3000, 1));
        store.Set("big", Bytes(3000, 2));
        Assert.Equal(Bytes(3000, 2), store.Get("big"));
    }

    [Fact]
    public void DeleteClearsBothPlaces()
    {
        var store = Store();
        store.Set("k", Bytes(3000));
        credentials.Items["NetKitty/k"] = [9]; // as if a crash left both behind
        store.Delete("k");
        Assert.Empty(credentials.Items);
        Assert.False(File.Exists(store.FileFor("k")));
        Assert.Null(store.Get("k"));
    }

    [Fact]
    public void TheCredentialWinsWhenBothExist()
    {
        var store = Store();
        store.Set("k", Bytes(3000));
        credentials.Items["NetKitty/k"] = [9];
        Assert.Equal([9], store.Get("k"));
    }

    [Fact]
    public void AFailedMoveToAFileLeavesTheOldValueInForce()
    {
        var store = Store();
        store.Set("k", [1]);
        credentials.DeleteStatus = 5; // ERROR_ACCESS_DENIED
        Assert.Throws<CoreException.SecretStore>(() => store.Set("k", Bytes(3000)));
        credentials.DeleteStatus = null;
        Assert.Equal([1], store.Get("k"));
    }

    [Fact]
    public void AFailedDeleteNeverLeavesTheFileAsTheValue()
    {
        var store = Store();
        store.Set("k", Bytes(3000));
        credentials.Items["NetKitty/k"] = [9];
        credentials.DeleteStatus = 5;
        Assert.Throws<CoreException.SecretStore>(() => store.Delete("k"));
        Assert.False(File.Exists(store.FileFor("k")), "the file goes first");
    }

    [Fact]
    public void AFileCannotStandInForAnotherKey()
    {
        var store = Store();
        store.Set("secret_key.a@example.com", Bytes(3000));
        Directory.CreateDirectory(store.SecretsDirectory);
        File.Copy(store.FileFor("secret_key.a@example.com"), store.FileFor("account_key"));
        Assert.Throws<CoreException.SecretStore>(() => store.Get("account_key"));
    }

    [Fact]
    public void ErrorsCarryTheCodeAndNeverTheKey()
    {
        var store = Store();
        credentials.ReadStatus = 1783;
        var read = Assert.Throws<CoreException.SecretStore>(() => store.Get("secret_key.private@example.com"));
        Assert.Contains("1783", read.reason);
        Assert.DoesNotContain("private", read.reason);

        credentials.ReadStatus = null;
        credentials.WriteStatus = 5;
        var write = Assert.Throws<CoreException.SecretStore>(() => store.Set("secret_key.private@example.com", [1]));
        Assert.DoesNotContain("private", write.reason);
    }

    [Fact]
    public void ACorruptFileFailsWithoutLeakingThePath()
    {
        var store = Store();
        Directory.CreateDirectory(store.SecretsDirectory);
        File.WriteAllBytes(store.FileFor("secret_key.private@example.com"), new byte[40]);
        var e = Assert.Throws<CoreException.SecretStore>(() => store.Get("secret_key.private@example.com"));
        Assert.DoesNotContain(dir, e.reason);
        Assert.DoesNotContain("private", e.reason);
    }

    [Fact]
    public void ANoLogonSessionErrorSaysSo()
    {
        var store = Store();
        credentials.WriteStatus = Win32.ErrorNoSuchLogonSession;
        var e = Assert.Throws<CoreException.SecretStore>(() => store.Set("k", [1]));
        Assert.Contains("logon session", e.reason);
    }

    [Fact]
    public void AnIsolatedDataFolderGetsItsOwnNamespace()
    {
        var real = Path.Combine(dir, "Real", "NetKitty");
        Assert.Equal("NetKitty", WindowsSecretStore.NamespaceFor(real, real));
        Assert.Equal("NetKitty", WindowsSecretStore.NamespaceFor(real + Path.DirectorySeparatorChar, real));
        var isolated = WindowsSecretStore.NamespaceFor(Path.Combine(dir, "live-1"), real);
        Assert.Matches("^NetKitty-[0-9a-f]{12}$", isolated);
        Assert.NotEqual(isolated, WindowsSecretStore.NamespaceFor(Path.Combine(dir, "live-2"), real));

        var store = new WindowsSecretStore(dir, credentials, new FakeProtector(), isolated);
        store.Set("account_key", [1]);
        Assert.True(credentials.Items.ContainsKey(isolated + "/account_key"));
        Assert.False(credentials.Items.ContainsKey("NetKitty/account_key"));
    }

    [Fact]
    public async Task TheCoreKeepsItsVaultKeyInTheStore()
    {
        var store = Store();
        using var core = new NetKittyCore(Path.Combine(dir, "vault.db"), "test", ClientPlatform.Windows, store, null, false);
        await core.CreateLocalVault();
        Assert.Contains(credentials.Items.Keys, k => k.StartsWith("NetKitty/"));
    }

    [Fact]
    public void ForThisUserNeedsWindows()
    {
        if (OperatingSystem.IsWindows()) return;
        Assert.Throws<PlatformNotSupportedException>(() => WindowsSecretStores.ForThisUser(dir));
    }
}

public sealed class WindowsFactAttribute : FactAttribute
{
    public WindowsFactAttribute()
    {
        if (!OperatingSystem.IsWindows()) Skip = "Windows only";
    }
}

/// Skips on other OSes, and on Windows logons without a credential set (an ssh session
/// with key auth has none: Credential Manager answers ERROR_NO_SUCH_LOGON_SESSION).
public sealed class CredentialManagerFactAttribute : FactAttribute
{
    public CredentialManagerFactAttribute()
    {
        if (!OperatingSystem.IsWindows()) { Skip = "Windows only"; return; }
        var status = new CredentialManagerBackend().Read("NetKitty-probe/none", out _);
        if (status == Win32.ErrorNoSuchLogonSession) Skip = "Credential Manager has no logon session here";
    }
}

/// The real Credential Manager and DPAPI, on Windows. Uses a namespace of its own and
/// cleans up after itself.
public class RealWindowsSecretStoreTests : IDisposable
{
    readonly string dir = Directory.CreateTempSubdirectory("nk-winsecrets-").FullName;
    readonly string ns = "NetKitty-test-" + Guid.NewGuid().ToString("N")[..8];

    public void Dispose()
    {
        if (OperatingSystem.IsWindows())
        {
            var backend = new CredentialManagerBackend();
            foreach (var k in new[] { "small", "big" }) backend.Delete($"{ns}/{k}");
        }
        Directory.Delete(dir, true);
    }

    [CredentialManagerFact]
    public void RoundTripsSmallAndLargeValues()
    {
        if (!OperatingSystem.IsWindows()) return;
        var store = new WindowsSecretStore(dir, new CredentialManagerBackend(), new DpapiProtector(), ns);
        Assert.Null(store.Get("small"));
        store.Set("small", [1, 2, 3]);
        Assert.Equal([1, 2, 3], store.Get("small"));

        var big = Enumerable.Range(0, 10_000).Select(i => (byte)i).ToArray();
        store.Set("big", big);
        Assert.Equal(big, store.Get("big"));
        Assert.NotEqual(big, File.ReadAllBytes(store.FileFor("big")));

        store.Delete("small");
        store.Delete("big");
        Assert.Null(store.Get("small"));
        Assert.Null(store.Get("big"));
    }

    [WindowsFact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public void DpapiRoundTripsAndChecksTheEntropy()
    {
        var dpapi = new DpapiProtector();
        var cipher = dpapi.Protect([5, 6, 7], [1]);
        Assert.Equal([5, 6, 7], dpapi.Unprotect(cipher, [1]));
        Assert.ThrowsAny<CryptographicException>(() => dpapi.Unprotect(cipher, [2]));
    }
}
