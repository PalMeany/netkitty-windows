using CommunityToolkit.Mvvm.ComponentModel;
using NetKitty.Core.Ffi;

namespace NetKitty.Logic.Vault;

/// What the security key asks of the user right now.
public abstract record SecurityKeyPrompt(SecurityKeyRequest Request)
{
    /// Waiting for a touch, until the core says it is done.
    public sealed record Touch(SecurityKeyRequest Request) : SecurityKeyPrompt(Request);
    /// The key's PIN. `Retry` after a wrong one.
    public sealed record Pin(SecurityKeyRequest Request, bool Retry) : SecurityKeyPrompt(Request);

    /// Where the key is used, in a line: whose sign-in, or that a key is being made.
    public string PurposeText
    {
        get
        {
            if (Request.Purpose == SecurityKeyPurpose.Generate) return "To make a new key on it.";
            var user = Request.Username is { } name ? UntrustedText.SingleLine(name, 60) + "@" : "";
            var where = Request.Host is { } host ? UntrustedText.SingleLine(host, 120) : "the server";
            var port = Request.Port is { } p && p != 22 ? $":{p}" : "";
            return Request.JumpIndex is { } jump
                ? $"To sign in to jump host {jump + 1}, {user}{where}{port}."
                : $"To sign in to {user}{where}{port}.";
        }
    }
}

/// Tells the user to touch their FIDO2 security key, and asks for its PIN. One for the app,
/// registered with the core when it is adopted (see `AppModel.InitVault`). The PIN goes straight
/// back to the core and is never kept or logged. A view shows `Current` and answers.
public sealed partial class SecurityKeyPrompts : ObservableObject, SecurityKeyPrompter
{
    readonly SynchronizationContext? context;
    TaskCompletionSource<string?>? pinReply;

    [ObservableProperty] private SecurityKeyPrompt? current;

    /// Cancel while a touch is awaited: the app stops the connections that are signing in.
    public Action? OnCancelTouch { get; set; }

    public SecurityKeyPrompts() => context = SynchronizationContext.Current;

    /// Whether this build of the core can use security keys at all.
    public static bool Supported
    {
        get
        {
            try { return NetkittyFfiMethods.SecurityKeysSupported(); }
            catch (Exception) { return false; }
        }
    }

    void Post(Action action)
    {
        if (context is null || SynchronizationContext.Current == context) action();
        else context.Post(_ => action(), null);
    }

    // The core's calls, on its own threads.

    public void OnTouchNeeded(SecurityKeyRequest request) => Post(() =>
    {
        // A PIN prompt on screen stays: the touch comes after it.
        if (Current is SecurityKeyPrompt.Pin) return;
        Current = new SecurityKeyPrompt.Touch(request);
    });

    public void OnTouchFinished() => Post(() =>
    {
        if (Current is SecurityKeyPrompt.Touch) Current = null;
    });

    /// Asks for the PIN. Null means cancelled. A second ask cancels the first.
    public Task<string?> RequestPin(SecurityKeyRequest request, bool retry)
    {
        var reply = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(() =>
        {
            AnswerPin(null);
            pinReply = reply;
            Current = new SecurityKeyPrompt.Pin(request, retry);
        });
        return reply.Task;
    }

    /// The view's answer to a PIN prompt: the PIN, or null to cancel.
    public void AnswerPin(string? pin)
    {
        if (pinReply is not { } reply) return;
        pinReply = null;
        if (Current is SecurityKeyPrompt.Pin) Current = null;
        reply.TrySetResult(string.IsNullOrEmpty(pin) ? null : pin);
    }

    /// Cancel on the prompt.
    public void Cancel()
    {
        switch (Current)
        {
            case SecurityKeyPrompt.Pin:
                AnswerPin(null);
                break;
            case SecurityKeyPrompt.Touch:
                Current = null;
                OnCancelTouch?.Invoke();
                break;
        }
    }
}
