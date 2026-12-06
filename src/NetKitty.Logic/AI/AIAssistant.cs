using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using NetKitty.Core.Ffi;
using NetKitty.Logic.Terminal;

namespace NetKitty.Logic.AI;

/// Preference keys, the same as the Mac's `DefaultsKey`.
public static class AIPreferenceKeys
{
    public const string Endpoint = "aiEndpoint";
    public const string Model = "aiModel";
    public const string KeySaved = "aiKeySaved";
}

/// Settings → AI, and the calls the app makes with it. Create and use it on the UI thread:
/// the secret store is read on the thread pool, and awaits come back through the UI
/// thread's SynchronizationContext.
public sealed partial class AIAssistant : ObservableObject
{
    public const string KeyName = "netkitty.ai.api_key";
    public const string DefaultModel = "gpt-4o-mini";

    readonly IPreferenceStore preferences;
    readonly SecretStore secrets;
    readonly HttpClient? http;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsConfigured), nameof(EndpointError))]
    private string endpoint;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsConfigured))]
    private string model;

    /// A key was saved. Kept as a preference, so that showing Settings never reads the
    /// secret store.
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsConfigured))]
    private bool hasKey;

    /// `http` is null in the app (a shared client without cookies); tests pass one on a fake
    /// handler.
    public AIAssistant(IPreferenceStore preferences, SecretStore secrets, HttpClient? http = null)
    {
        this.preferences = preferences;
        this.secrets = secrets;
        this.http = http;
        endpoint = preferences.GetString(AIPreferenceKeys.Endpoint) ?? AIEndpoint.DefaultUrl;
        model = preferences.GetString(AIPreferenceKeys.Model) ?? DefaultModel;
        hasKey = preferences.GetBool(AIPreferenceKeys.KeySaved) ?? false;
    }

    partial void OnEndpointChanged(string value) => preferences.Set(AIPreferenceKeys.Endpoint, value);
    partial void OnModelChanged(string value) => preferences.Set(AIPreferenceKeys.Model, value);
    partial void OnHasKeyChanged(bool value) => preferences.Set(AIPreferenceKeys.KeySaved, value);

    /// Ready to be asked: a key, a model and an endpoint.
    public bool IsConfigured => HasKey && Model.Trim(' ').Length > 0 && AIEndpoint.IsValid(Endpoint);

    /// What Settings shows under the endpoint field, or null when it is fine.
    public string? EndpointError => AIEndpoint.IsValid(Endpoint) ? null : new AIException(AIErrorKind.BadEndpoint).Message;

    /// Saves a pasted key, trimmed. A blank one is ignored.
    public async Task SaveKey(string key)
    {
        var trimmed = key.Trim();
        if (trimmed.Length == 0) return;
        await Task.Run(() => secrets.Set(KeyName, Encoding.UTF8.GetBytes(trimmed)));
        HasKey = true;
    }

    public async Task RemoveKey()
    {
        await Task.Run(() => secrets.Delete(KeyName));
        HasKey = false;
    }

    /// Reads the key off the UI thread, for one request.
    async Task<AIClient> Client()
    {
        var data = await Task.Run(() => secrets.Get(KeyName));
        var key = data is null ? "" : Encoding.UTF8.GetString(data);
        if (key.Length == 0)
        {
            HasKey = false;
            throw new AIException(AIErrorKind.NoKey);
        }
        return new AIClient(Endpoint, Model, key, http);
    }

    /// Settings → AI → Test: one tiny request.
    public async Task Test(CancellationToken cancellation = default) =>
        await (await Client()).Complete(AIPrompts.Test, 5, cancellation);

    /// Ask AI: a shell command for a request in plain words. Shown, never run by itself.
    public async Task<string> Command(string request, string? os, string? lastOutput, CancellationToken cancellation = default)
    {
        var reply = await (await Client()).Complete(AIPrompts.Command(request, os, lastOutput), 400, cancellation);
        var command = AIPrompts.CleanCommand(reply);
        return command.Length == 0 ? throw new AIException(AIErrorKind.Empty) : command;
    }

    /// Write with AI, in a snippet editor: a script from a description.
    public async Task<string> Snippet(string description, string? os = null, CancellationToken cancellation = default)
    {
        var reply = await (await Client()).Complete(AIPrompts.Snippet(description, os), 800, cancellation);
        var script = AIPrompts.CleanCommand(reply);
        return script.Length == 0 ? throw new AIException(AIErrorKind.Empty) : script;
    }

    /// Autocomplete: the whole line, or null when the model has nothing or fails.
    public async Task<string?> Completion(string line, string? os, CancellationToken cancellation = default)
    {
        try { return await (await Client()).Complete(AIPrompts.Completion(line, os), 80, cancellation); }
        catch (Exception) { return null; }
    }

    /// The autocomplete hook: after a pause in typing, with "Suggest with AI too" on, the
    /// model may add one suggestion. Null when not set up, the line is shorter than three
    /// characters, or the reply does not go on from what was typed.
    public async Task<AISuggestion?> Suggestion(string input, string? os, CancellationToken cancellation = default)
    {
        if (!IsConfigured || input.Length < 3) return null;
        var completion = await Completion(input, os, cancellation);
        if (completion is null || cancellation.IsCancellationRequested) return null;
        return AIPrompts.Suggestion(input, completion);
    }
}

/// An AI failure as one plain sentence.
public static class AIErrorText
{
    public static string Message(Exception error) => error switch
    {
        AIException ai => ai.Message,
        OperationCanceledException => "Cancelled.",
        _ => error.DisplayMessage(),
    };
}
