using NetKitty.Core.Ffi;

namespace NetKitty.Logic.Vault;

/// Text for the UI from an error, as `displayMessage` on the Mac. Core errors never carry a
/// secret, so nothing secret can reach this. The vault area keeps its own copy so that it
/// needs nothing from another area.
public static class ErrorText
{
    /// True for what the user chose to do, which must not be shown as a failure.
    public static bool IsUserChoice(Exception error) =>
        error is CoreException.AuthCancelled or CoreException.Cancelled or OperationCanceledException;

    public static string Display(Exception error) => error switch
    {
        CoreException.Locked => "The vault is locked.",
        CoreException.NotInitialized => "There is no vault on this PC yet.",
        CoreException.ReadOnly => "This is read-only: it is in a team vault you can only view, or a newer NetKitty wrote it.",
        CoreException.NotFound => "That item no longer exists.",
        CoreException.InvalidInput e => $"That is not valid: {e.reason}.",
        CoreException.HostKeyChanged e => $"The host key for {e.host} changed.",
        CoreException.HostKeyRejected => "The host key was not trusted.",
        CoreException.AuthFailed => "The server rejected the sign-in.",
        CoreException.AuthCancelled => "Sign-in was cancelled.",
        CoreException.InvalidKey => "The private key is invalid, or the passphrase is wrong.",
        CoreException.InvalidCertificate e => $"That certificate can’t be used: {e.reason}.",
        CoreException.JumpHostFailed e => $"Jump host {e.hopIndex + 1} ({HostRecordExtensions.AddressText(e.host, e.port)}) failed: {e.reason}.",
        CoreException.JumpChainInvalid e => $"The jump host route is not valid: {e.reason}.",
        CoreException.ProxyFailed e => $"The proxy failed: {e.reason}.",
        CoreException.SerialFailed e => $"The serial port failed: {e.reason}.",
        CoreException.MoshFailed e => $"Mosh could not start: {e.reason}.",
        CoreException.SecurityKeyFailed e => $"The security key failed: {e.reason}.",
        CoreException.NoIdentity => "This host has no identity, so there is no username to sign in with. Choose one in the host's settings, or set a default on its group.",
        CoreException.Cancelled => "Cancelled.",
        CoreException.Ssh e => $"SSH error: {e.reason}.",
        CoreException.Network e => $"Could not reach the server: {e.reason}.",
        CoreException.SecretStore e => $"Credential store error: {e.reason}.",
        CoreException.Internal e => $"Internal error: {e.reason}.",
        CoreException.Protocol e => $"The server broke the protocol: {e.reason}.",
        CoreException.Server e => $"The server said: {e.message} ({e.code}, {e.status})",
        CoreException => "Something went wrong in the vault.",
        _ => error.Message,
    };
}
