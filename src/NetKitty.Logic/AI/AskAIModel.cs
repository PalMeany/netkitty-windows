using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace NetKitty.Logic.AI;

/// The focused terminal pane, as the Ask AI panel sees it. The session manager implements it.
public interface IAskAITerminal
{
    /// The pane's host system as the AI prompts name it (a `HostOS` raw value), or null.
    string? HostOS { get; }
    /// The pane's last `count` rows of text, oldest first, for "Include last output".
    IReadOnlyList<string> LastLines(int count);
    /// A live pane that takes input.
    bool CanSend { get; }
    /// Types `text` into the pane; `run` adds Enter.
    void Send(string text, bool run);
}

/// The side panel's Ask AI page, as `PanelAskAI` on the Mac: a request in plain words
/// becomes a shell command for this host, which is shown and can be changed. It goes to the
/// terminal only on Paste or Run.
public sealed partial class AskAIModel : ObservableObject, IDisposable
{
    /// "Include last output" sends this many rows.
    public const int OutputLines = 40;

    public AIAssistant AI { get; }
    readonly IAskAITerminal terminal;
    CancellationTokenSource? asking;

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(AskCommand))]
    private string request = "";

    [ObservableProperty] private bool includeOutput;

    /// The command the model sent, which the user may change before Paste or Run.
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(PasteCommand), nameof(RunCommand)), NotifyPropertyChangedFor(nameof(HasCommand))]
    private string command = "";

    [ObservableProperty] private string? error;

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(AskCommand))]
    private bool isWorking;

    public AskAIModel(AIAssistant ai, IAskAITerminal terminal)
    {
        AI = ai;
        this.terminal = terminal;
        AI.PropertyChanged += OnAIChanged;
    }

    void OnAIChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AIAssistant.IsConfigured) or null or "") OnPropertyChanged(nameof(IsConfigured));
    }

    /// False shows the "Ask AI for a command … Open Settings" page instead of the form.
    public bool IsConfigured => AI.IsConfigured;
    public bool HasCommand => Command.Length > 0;
    /// "For Linux (ubuntu)", under the field.
    public string SystemLabel => $"For {AIPrompts.SystemName(terminal.HostOS)}";

    /// Call when the focused pane changes or connects, so the label and buttons follow it.
    public void TerminalChanged()
    {
        OnPropertyChanged(nameof(SystemLabel));
        PasteCommand.NotifyCanExecuteChanged();
        RunCommand.NotifyCanExecuteChanged();
    }

    bool CanAsk() => !IsWorking && Request.Trim().Length > 0;

    [RelayCommand(CanExecute = nameof(CanAsk))]
    async Task Ask()
    {
        var text = Request.Trim();
        if (text.Length == 0 || asking is not null) return;
        Error = null;
        var os = terminal.HostOS;
        var output = IncludeOutput ? AIPrompts.LastOutput(terminal.LastLines(OutputLines), OutputLines) : null;
        var cancellation = new CancellationTokenSource();
        asking = cancellation;
        IsWorking = true;
        try
        {
            var reply = await AI.Command(text, os, output, cancellation.Token);
            if (!cancellation.IsCancellationRequested) Command = reply;
        }
        catch (Exception failure) when (failure is OperationCanceledException || cancellation.IsCancellationRequested) { }
        catch (Exception failure)
        {
            Error = AIErrorText.Message(failure);
        }
        finally
        {
            if (asking == cancellation)
            {
                asking = null;
                IsWorking = false;
            }
            cancellation.Dispose();
        }
    }

    /// Stops a request in flight; also when the panel goes away.
    [RelayCommand]
    public void Cancel()
    {
        asking?.Cancel();
        asking = null;
        IsWorking = false;
    }

    bool CanSend() => HasCommand && terminal.CanSend;

    /// Paste into the terminal, without running it.
    [RelayCommand(CanExecute = nameof(CanSend))]
    void Paste() => terminal.Send(Command, false);

    /// Run in the terminal.
    [RelayCommand(CanExecute = nameof(CanSend))]
    void Run() => terminal.Send(Command, true);

    public void Dispose()
    {
        Cancel();
        AI.PropertyChanged -= OnAIChanged;
    }
}
