using NetKitty.Core.Ffi;

namespace NetKitty.Logic.App;

/// What a `429 rate_limited` says, wherever it lands. It means "not yet", so it never reads
/// as something having gone wrong.
public static class RateLimit
{
    const string Lead = "The server is busy.";

    public static string Message(ulong? retryAfter) =>
        retryAfter is null or 0 ? $"{Lead} Try again shortly." : $"{Lead} Try again in about {Wait(retryAfter.Value)}.";

    static string Wait(ulong seconds)
    {
        if (seconds < 90) return seconds == 1 ? "1 second" : $"{seconds} seconds";
        var minutes = (seconds + 59) / 60;
        return minutes == 1 ? "1 minute" : $"{minutes} minutes";
    }

    /// True for text made by `Message`, so that a form can show it calmly.
    public static bool IsMessage(string text) => text.StartsWith(Lead, StringComparison.Ordinal);
}

/// Words for the core's errors, as `CoreError+Display.swift` on the Mac. Shared by every
/// area: `error.DisplayMessage()`. Nothing from a secret can reach this: core errors never
/// carry one.
public static class CoreErrors
{
    public static bool IsRateLimited(this Exception error) =>
        error is CoreException.Server { status: 429 };

    public static ulong? RetryAfterSeconds(this Exception error) =>
        (error as CoreException.Server)?.retryAfterSecs;

    /// True for what the user chose to do, which must not be shown as a failure.
    public static bool IsUserChoice(this Exception error) =>
        error is CoreException.AuthCancelled or CoreException.Cancelled;

    static string Name(SshAuthKind kind) => kind switch
    {
        SshAuthKind.PublicKey => "SSH key",
        SshAuthKind.Password => "password",
        _ => "keyboard-interactive",
    };

    static string List(IEnumerable<SshAuthKind> kinds)
    {
        var names = kinds.Select(Name).ToList();
        return names.Count switch
        {
            0 => "",
            1 => names[0],
            2 => $"{names[0]} and {names[1]}",
            _ => string.Join(", ", names.Take(names.Count - 1)) + ", and " + names[^1],
        };
    }

    /// Words a failed SSH sign-in. An empty `attempted` means the server offered nothing this
    /// identity can use, which is a different problem from a rejected credential.
    public static string AuthFailureMessage(SshAuthKind[] attempted, SshAuthKind[] offered, bool keyUnusable)
    {
        var parts = new List<string>();
        if (attempted.Length == 0)
        {
            parts.Add(offered.Length == 0
                ? "The server offered no sign-in method that NetKitty supports."
                : $"The server accepts only {List(offered)}, and this identity has nothing for that.");
        }
        else
        {
            parts.Add($"The server rejected the {List(attempted)}.");
            var untried = offered.Where(k => !attempted.Contains(k)).ToList();
            if (untried.Count > 0) parts.Add($"It would also accept {List(untried)}.");
        }
        if (keyUnusable) parts.Add("The saved SSH key could not be read, so it was skipped. Check its passphrase.");
        return string.Join(" ", parts);
    }

    /// Text for the UI.
    public static string DisplayMessage(this Exception error) => error switch
    {
        CoreException.Locked => "The vault is locked.",
        CoreException.NotInitialized => "There is no vault on this PC yet.",
        CoreException.NotSignedIn => "You are not signed in.",
        CoreException.SessionExpired => "Your session has ended. Sign in again.",
        CoreException.SecretKeyRequired => "This account needs its secret key.",
        CoreException.WrongCredentials => "The email, password or secret key is wrong.",
        CoreException.WrongRecoveryCode => "That recovery code is wrong.",
        CoreException.CredentialChangeUnknown => "NetKitty couldn’t confirm whether the server made the change.",
        CoreException.WeakPassword e => $"That password is too weak: {e.reason}.",
        CoreException.KdfRejected e => "The server offered unsafe key derivation settings, so NetKitty stopped. "
            + $"Your password was not used. Details: {e.reason}",
        CoreException.InvalidServerUrl e => $"That server URL is not valid: {e.reason}.",
        CoreException.NotNetKitty e => $"That is not a compatible NetKitty server: {e.reason}.",
        CoreException.Network e => $"Could not reach the server: {e.reason}.",
        CoreException.Server e when e.status == 429 || e.code == "rate_limited" => RateLimit.Message(e.retryAfterSecs),
        CoreException.Server { code: "registration_closed" } => "This server is not accepting new accounts.",
        CoreException.Server e => $"The server said: {e.message} ({e.code}, {e.status})",
        CoreException.Protocol e => $"The server broke the protocol: {e.reason}.",
        CoreException.ReadOnly => "This is read-only: it is in a team vault you can only view, or a newer NetKitty wrote it.",
        CoreException.NotFound => "That item no longer exists.",
        CoreException.InvalidInput e => $"That is not valid: {e.reason}.",
        CoreException.KdfChanged => "The sign-in settings for this account changed. Sign out, then sign in again to review that.",
        CoreException.LocalVaultExists => "This PC already has a vault that belongs to another account.",
        CoreException.HostKeyChanged e => $"The host key for {e.host} changed.",
        CoreException.HostKeyRejected => "The host key was not trusted.",
        CoreException.AuthFailed e => AuthFailureMessage(e.attempted, e.offered, e.keyUnusable),
        CoreException.AuthCancelled => "Sign-in was cancelled.",
        CoreException.InvalidKey => "The private key is invalid, or the passphrase is wrong.",
        CoreException.InvalidCertificate e => $"That certificate can’t be used: {e.reason}.",
        CoreException.JumpHostFailed e =>
            $"Jump host {e.hopIndex + 1} ({(e.port == 22 ? e.host : $"{e.host}:{e.port}")}) failed: {e.reason}.",
        CoreException.JumpChainInvalid e => $"The jump host route is not valid: {e.reason}.",
        CoreException.ProxyFailed e => $"The proxy failed: {e.reason}.",
        CoreException.SerialFailed e => $"The serial port failed: {e.reason}.",
        CoreException.MoshFailed e => $"Mosh could not start: {e.reason}.",
        CoreException.SecurityKeyFailed e => $"The security key failed: {e.reason}.",
        CoreException.NoIdentity => "This host has no identity, so there is no username to sign in with. "
            + "Choose one in the host's settings, or set a default on its group.",
        CoreException.Cancelled => "Cancelled.",
        CoreException.Ssh e => $"SSH error: {e.reason}.",
        CoreException.SecretStore e => $"Credential Manager error: {e.reason}.",
        CoreException.Internal e => $"Internal error: {e.reason}.",
        _ => error.Message,
    };
}
