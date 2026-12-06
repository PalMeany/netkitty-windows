using NetKitty.Core.Ffi;

namespace NetKitty.Logic.Sftp;

/// Words a failure for the SFTP tab, as `displayMessage` on the Mac. Core errors never
/// carry a secret, and neither does anything built here.
public static class SftpErrors
{
    /// True for what the user chose to do, which must not be shown as a failure.
    public static bool IsUserChoice(Exception error) =>
        error is CoreException.Cancelled or CoreException.AuthCancelled or OperationCanceledException;

    public static string Message(Exception error) => error switch
    {
        CoreException.Cancelled => "Cancelled.",
        CoreException.Locked => "The vault is locked.",
        CoreException.NotFound => "That host no longer exists.",
        CoreException.Ssh e => Sentence(e.@reason),
        CoreException.Network e => $"Could not reach the host: {e.@reason}.",
        CoreException.InvalidInput e => $"That is not valid: {e.@reason}.",
        CoreException.HostKeyChanged e => $"The host key for {e.@host} changed. Review it in the host's terminal before connecting.",
        CoreException.HostKeyRejected => "The host key was not trusted.",
        CoreException.AuthFailed e => AuthFailed(e),
        CoreException.AuthCancelled => "Sign-in was cancelled.",
        CoreException.InvalidKey => "The private key is invalid, or the passphrase is wrong.",
        CoreException.InvalidCertificate e => $"That certificate can’t be used: {e.@reason}.",
        CoreException.JumpHostFailed e => $"Jump host {e.@hopIndex + 1} ({(e.@port == 22 ? e.@host : $"{e.@host}:{e.@port}")}) failed: {e.@reason}.",
        CoreException.JumpChainInvalid e => $"The jump host route is not valid: {e.@reason}.",
        CoreException.ProxyFailed e => $"The proxy failed: {e.@reason}.",
        CoreException.NoIdentity => "This host has no identity to sign in with.",
        CoreException.SecurityKeyFailed e => $"The security key failed: {e.@reason}.",
        CoreException.Protocol e => $"The server broke the protocol: {e.@reason}.",
        CoreException.Internal e => $"Something went wrong inside NetKitty: {e.@reason}.",
        CoreException => "Something went wrong.",
        UnauthorizedAccessException => "Windows refused access to that file or folder.",
        _ => error.Message,
    };

    static string Sentence(string reason)
    {
        var text = UntrustedText.SingleLine(reason, 300);
        if (text.Length == 0) return "The server refused.";
        text = char.ToUpperInvariant(text[0]) + text[1..];
        return text.EndsWith('.') ? text : text + ".";
    }

    static string Kinds(SshAuthKind[] kinds) => string.Join(", ", kinds.Select(kind => kind switch
    {
        SshAuthKind.PublicKey => "SSH key",
        SshAuthKind.Password => "password",
        _ => "keyboard-interactive",
    }));

    static string AuthFailed(CoreException.AuthFailed e)
    {
        var parts = new List<string>();
        if (e.@attempted.Length == 0)
        {
            parts.Add(e.@offered.Length == 0
                ? "The server offered no sign-in method that NetKitty supports."
                : $"The server accepts only {Kinds(e.@offered)}, and this identity has nothing for that.");
        }
        else
        {
            parts.Add($"The server rejected the {Kinds(e.@attempted)}.");
            var untried = e.@offered.Where(kind => !e.@attempted.Contains(kind)).ToArray();
            if (untried.Length > 0) parts.Add($"It would also accept {Kinds(untried)}.");
        }
        if (e.@keyUnusable) parts.Add("The saved SSH key could not be read, so it was skipped. Check its passphrase.");
        return string.Join(" ", parts);
    }
}
