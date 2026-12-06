using NetKitty.Core.Ffi;

namespace NetKitty.Core.Platform;

/// The secret store the app uses. Owner: platform.
/// STUB from the scaffold: the platform agent writes the Credential Manager / DPAPI store.
public static class WindowsSecretStores
{
    public static SecretStore ForThisUser() => throw new PlatformNotSupportedException("not written yet");
}
