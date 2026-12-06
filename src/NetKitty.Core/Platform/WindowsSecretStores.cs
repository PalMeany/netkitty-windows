using NetKitty.Core.Ffi;

namespace NetKitty.Core.Platform;

/// The secret store the app uses: Credential Manager, with DPAPI files for large values.
/// See <see cref="WindowsSecretStore"/>. Owner: platform.
public static class WindowsSecretStores
{
    /// The store for this Windows user and the app's data folder: `NETKITTY_DATA_DIR` when
    /// set, otherwise %LOCALAPPDATA%\NetKitty (the same rule as `AppEnvironment`).
    public static SecretStore ForThisUser() => ForThisUser(DataDirectory());

    /// The store for an explicit data folder. A folder other than the default one gets
    /// its own credential namespace, so that isolated runs never touch the real secrets.
    public static SecretStore ForThisUser(string dataDirectory)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("the Windows secret store needs Windows");
        return new WindowsSecretStore(
            dataDirectory, new CredentialManagerBackend(), new DpapiProtector(),
            WindowsSecretStore.NamespaceFor(dataDirectory, DefaultDataDirectory()));
    }

    static string DefaultDataDirectory() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NetKitty");

    static string DataDirectory() =>
        Environment.GetEnvironmentVariable("NETKITTY_DATA_DIR") is { Length: > 0 } custom
            ? custom
            : DefaultDataDirectory();
}
