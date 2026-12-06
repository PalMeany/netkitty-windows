using CommunityToolkit.Mvvm.ComponentModel;
using NetKitty.Core.Ffi;

namespace NetKitty.Logic.Sftp;

/// Opens a host's files. The app's default connects on its own; the terminal's connection
/// pool can take its place to share one connection per host.
public interface ISftpConnector
{
    /// Connects, signs in and opens the SFTP subsystem. Cancelling throws
    /// `CoreException.Cancelled`.
    Task<IFileSource> OpenAsync(string hostId, CancellationToken cancel);
}

/// Connects through the core: its own SSH connection per pane, closed with the pane.
public sealed class CoreSftpConnector(NetKittyCore core, HostKeyVerifier verifier, AuthPrompter prompter) : ISftpConnector
{
    public async Task<IFileSource> OpenAsync(string hostId, CancellationToken cancel)
    {
        var ssh = await RemoteFileSource.WithCancel(cancel, handle => core.ConnectHost(hostId, verifier, prompter, handle));
        try
        {
            var sftp = await RemoteFileSource.WithCancel(cancel, handle => ssh.OpenSftp(handle));
            return new RemoteFileSource(hostId, sftp, async () =>
            {
                try { await ssh.Close(); }
                finally { ssh.Dispose(); }
            });
        }
        catch
        {
            try { await ssh.Close(); } catch (Exception) { }
            ssh.Dispose();
            throw;
        }
    }
}

/// A question connecting has for the user.
public abstract record SftpPrompt;
/// A host seen for the first time: trust its key?
public sealed record HostKeyPrompt(PresentedHostKey Key) : SftpPrompt;
/// A password the identity has not saved, or the server's keyboard-interactive questions.
public sealed record AuthPrompt(AuthPromptRequest Request) : SftpPrompt;

/// Asks the user what connecting needs, one question at a time, on the UI thread. The view
/// shows `Current` and answers it. Answers are secrets: nothing here keeps or logs them.
public sealed partial class SftpPrompts : ObservableObject, HostKeyVerifier, AuthPrompter
{
    [ObservableProperty] private SftpPrompt? current;

    readonly UiDispatcher ui;
    readonly SemaphoreSlim one = new(1, 1);
    TaskCompletionSource<object?>? pending;

    public SftpPrompts(UiDispatcher? ui = null) => this.ui = ui ?? new UiDispatcher();

    public async Task<bool> ConfirmNewHost(PresentedHostKey key) =>
        await Ask(new HostKeyPrompt(key)) is true;

    public async Task<AuthPromptResponse> Prompt(AuthPromptRequest request) =>
        await Ask(new AuthPrompt(request)) as AuthPromptResponse ?? new AuthPromptResponse.Cancelled();

    async Task<object?> Ask(SftpPrompt prompt)
    {
        await one.WaitAsync();
        try
        {
            var answer = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
            ui.Post(() =>
            {
                pending = answer;
                Current = prompt;
            });
            return await answer.Task;
        }
        finally
        {
            one.Release();
        }
    }

    public void AnswerHostKey(bool trust) => Answer(trust);

    /// One answer per field, in order; null cancels, which fails the connection.
    public void AnswerAuth(string[]? answers) =>
        Answer(answers is null ? new AuthPromptResponse.Cancelled() : new AuthPromptResponse.Answers(answers));

    void Answer(object? value)
    {
        var answer = pending;
        pending = null;
        Current = null;
        answer?.TrySetResult(value);
    }

    /// Cancels a question nobody will answer, as when the tab goes.
    public void CancelPending()
    {
        if (Current is HostKeyPrompt) AnswerHostKey(false);
        else if (Current is AuthPrompt) AnswerAuth(null);
    }
}
