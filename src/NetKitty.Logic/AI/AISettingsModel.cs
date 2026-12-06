using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetKitty.Logic.Terminal;

namespace NetKitty.Logic.AI;

/// Settings → AI, as `AISettingsView` on the Mac: endpoint and model bind to `AI` directly;
/// the key is pasted here, saved to the secret store, and never read back into the field.
public sealed partial class AISettingsModel : ObservableObject, IDisposable
{
    public const string Footer =
        "NetKitty has no AI service of its own. Requests go from this PC straight to the endpoint below, "
        + "with your key, and only when you ask: Ask AI in a terminal’s side panel, Write with AI in a "
        + "snippet, and autocomplete if you turn it on below.";
    public const string EndpointHelp =
        "Any server with an OpenAI-compatible /chat/completions, such as OpenAI, OpenRouter, or Ollama and LM Studio on this PC.";
    public const string TestPassed = "The endpoint answered.";

    public AIAssistant AI { get; }

    /// The secret field. Cleared once saved.
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(SaveKeyCommand))]
    private string keyText = "";

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(SaveKeyCommand), nameof(RemoveKeyCommand), nameof(TestCommand))]
    private bool isWorking;

    /// After Test, Save or Remove: what happened. `StatusIsError` picks the danger colour;
    /// otherwise it is the accent with a check mark.
    [ObservableProperty] private string? status;
    [ObservableProperty] private bool statusIsError;

    public AISettingsModel(AIAssistant ai)
    {
        AI = ai;
        AI.PropertyChanged += OnAIChanged;
    }

    void OnAIChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AIAssistant.HasKey))
        {
            OnPropertyChanged(nameof(KeyPrompt));
            RemoveKeyCommand.NotifyCanExecuteChanged();
        }
        if (e.PropertyName is nameof(AIAssistant.IsConfigured))
        {
            OnPropertyChanged(nameof(CanUseAISuggestions));
            TestCommand.NotifyCanExecuteChanged();
        }
    }

    /// The key field's placeholder.
    public string KeyPrompt => AI.HasKey ? "Saved in Credential Manager. Paste a new one to replace it." : "Paste your API key";

    /// "Suggest with AI too" (autocomplete) is on only while this is true.
    public bool CanUseAISuggestions => AI.IsConfigured;

    bool CanSave() => !IsWorking && KeyText.Trim().Length > 0;

    [RelayCommand(CanExecute = nameof(CanSave))]
    async Task SaveKey()
    {
        IsWorking = true;
        try
        {
            await AI.SaveKey(KeyText);
            KeyText = "";
            Status = null;
        }
        catch (Exception error)
        {
            Show(error.DisplayMessage(), true);
        }
        finally { IsWorking = false; }
    }

    bool CanRemove() => !IsWorking && AI.HasKey;

    [RelayCommand(CanExecute = nameof(CanRemove))]
    async Task RemoveKey()
    {
        IsWorking = true;
        try
        {
            await AI.RemoveKey();
            Status = null;
        }
        catch (Exception error)
        {
            Show(error.DisplayMessage(), true);
        }
        finally { IsWorking = false; }
    }

    bool CanTest() => !IsWorking && AI.IsConfigured;

    [RelayCommand(CanExecute = nameof(CanTest))]
    async Task Test()
    {
        IsWorking = true;
        Status = null;
        try
        {
            await AI.Test();
            Show(TestPassed, false);
        }
        catch (Exception error)
        {
            Show(AIErrorText.Message(error), true);
        }
        finally { IsWorking = false; }
    }

    void Show(string text, bool isError)
    {
        StatusIsError = isError;
        Status = text;
    }

    public void Dispose() => AI.PropertyChanged -= OnAIChanged;
}
