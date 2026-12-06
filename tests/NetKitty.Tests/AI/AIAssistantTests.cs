using System.Net.Http;
using System.Text;
using NetKitty.Logic.AI;
using NetKitty.Logic.Terminal;
using Xunit;

namespace NetKitty.Tests.AI;

public class AIAssistantTests
{
    readonly FakeAIHandler handler = new();
    readonly MemoryPreferenceStore preferences = new();
    readonly MemorySecretStore secrets = new();

    AIAssistant Assistant() => new(preferences, secrets, new HttpClient(handler));

    [Fact]
    public async Task TheKeyLivesInTheSecretStoreOnly()
    {
        var ai = Assistant();
        Assert.Equal("https://api.openai.com/v1", ai.Endpoint);
        Assert.Equal("gpt-4o-mini", ai.Model);
        Assert.False(ai.HasKey);
        Assert.False(ai.IsConfigured);
        await ai.SaveKey("  sk-abc  ");
        Assert.Equal("sk-abc"u8.ToArray(), secrets.Get(AIAssistant.KeyName));
        Assert.Equal("netkitty.ai.api_key", AIAssistant.KeyName);
        Assert.True(ai.HasKey);
        Assert.True(ai.IsConfigured);
        Assert.True(Assistant().HasKey);
        // Only the fact that a key is saved goes into preferences.
        foreach (var key in new[] { AIPreferenceKeys.Endpoint, AIPreferenceKeys.Model, AIPreferenceKeys.KeySaved })
            Assert.NotEqual("sk-abc", preferences.GetString(key));
        Assert.True(preferences.GetBool("aiKeySaved"));
        await ai.SaveKey("   ");
        Assert.Equal("sk-abc"u8.ToArray(), secrets.Get(AIAssistant.KeyName));
        await ai.RemoveKey();
        Assert.Null(secrets.Get(AIAssistant.KeyName));
        Assert.False(ai.HasKey);
    }

    [Fact]
    public void EndpointAndModelAreRememberedAndMakeItConfigured()
    {
        var ai = Assistant();
        var changed = new List<string?>();
        ai.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        ai.Endpoint = "http://llm.example";
        Assert.Contains(nameof(AIAssistant.IsConfigured), changed);
        Assert.NotNull(ai.EndpointError);
        ai.Endpoint = "http://localhost:11434/v1";
        Assert.Null(ai.EndpointError);
        ai.Model = "llama3";
        var again = Assistant();
        Assert.Equal("http://localhost:11434/v1", again.Endpoint);
        Assert.Equal("llama3", again.Model);
        Assert.Equal("llama3", preferences.GetString("aiModel"));
        Assert.Equal("http://localhost:11434/v1", preferences.GetString("aiEndpoint"));
    }

    [Fact]
    public async Task AskingForACommand()
    {
        var ai = Assistant();
        ai.Endpoint = "https://llm.example/v1";
        Assert.Equal(AIErrorKind.NoKey, (await Assert.ThrowsAsync<AIException>(() => ai.Command("x", null, null))).Kind);
        await ai.SaveKey("sk-abc");
        handler.Reset(body: FakeAIHandler.Completion("```sh\nsudo systemctl restart nginx\n```"));
        Assert.Equal("sudo systemctl restart nginx", await ai.Command("restart nginx", "debian", null));
        Assert.Single(handler.Requests);
        Assert.Equal("Bearer sk-abc", handler.Requests[0].Authorization);

        handler.Reset(body: FakeAIHandler.Completion("tar -czf backup.tgz /srv"));
        Assert.Equal("tar -czf backup.tgz /srv", await ai.Snippet("back up /srv"));
        Assert.Contains("\"max_tokens\":800", handler.Requests[0].Body);

        handler.Reset(500, "{}");
        Assert.Null(await ai.Completion("git ch", null));

        handler.Reset(body: FakeAIHandler.Completion("ok"));
        await ai.Test();
        Assert.Contains("\"max_tokens\":5", handler.Requests[0].Body);
    }

    [Fact]
    public async Task AKeyGoneFromTheStoreSaysSo()
    {
        var ai = Assistant();
        await ai.SaveKey("sk-abc");
        secrets.Delete(AIAssistant.KeyName);
        Assert.Equal(AIErrorKind.NoKey, (await Assert.ThrowsAsync<AIException>(() => ai.Test())).Kind);
        Assert.False(ai.HasKey);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task TheAutocompleteHook()
    {
        var ai = Assistant();
        handler.Reset(body: FakeAIHandler.Completion("git checkout main"));
        Assert.Null(await ai.Suggestion("git ch", null)); // not set up: nothing is sent
        Assert.Empty(handler.Requests);
        await ai.SaveKey("sk-abc");
        Assert.Null(await ai.Suggestion("gi", null)); // too short
        Assert.Empty(handler.Requests);
        Assert.Equal(new AISuggestion("git checkout main", "eckout main"), await ai.Suggestion("git ch", "ubuntu"));
        Assert.Equal(80, (int?)System.Text.Json.Nodes.JsonNode.Parse(handler.Requests[0].Body)!["max_tokens"]);
    }

    [Fact]
    public void ErrorText()
    {
        Assert.Equal("Add an API key in Settings → AI.", AIErrorText.Message(new AIException(AIErrorKind.NoKey)));
        Assert.Equal("Cancelled.", AIErrorText.Message(new OperationCanceledException()));
        Assert.Equal("The vault is locked.", AIErrorText.Message(new NetKitty.Core.Ffi.CoreException.Locked()));
        Assert.Equal("The endpoint answered 500. boom", AIException.Http(500, "boom").Message);
        Assert.Equal("The endpoint says too many requests. Try again in a moment.", AIException.Http(429, null).Message);
    }
}

public class AskAIModelTests
{
    sealed class FakeTerminal : IAskAITerminal
    {
        public string? HostOS { get; set; } = "ubuntu";
        public bool CanSend { get; set; } = true;
        public readonly List<(string Text, bool Run)> Sent = [];
        public IReadOnlyList<string> LastLines(int count) => ["$ apt install foo", "E: Unable to locate package foo", ""];
        public void Send(string text, bool run) => Sent.Add((text, run));
    }

    readonly FakeAIHandler handler = new();
    readonly FakeTerminal terminal = new();

    async Task<AskAIModel> Model(bool withKey = true)
    {
        var ai = new AIAssistant(new MemoryPreferenceStore(), new MemorySecretStore(), new HttpClient(handler));
        if (withKey) await ai.SaveKey("sk-abc");
        return new AskAIModel(ai, terminal);
    }

    [Fact]
    public async Task AskShowsTheCommandAndSendsItOnlyOnPasteOrRun()
    {
        var model = await Model();
        Assert.True(model.IsConfigured);
        Assert.Equal("For Linux (ubuntu)", model.SystemLabel);
        Assert.False(model.AskCommand.CanExecute(null));
        model.Request = "install foo";
        Assert.True(model.AskCommand.CanExecute(null));
        Assert.False(model.PasteCommand.CanExecute(null));

        handler.Reset(body: FakeAIHandler.Completion("sudo apt install foo"));
        await model.AskCommand.ExecuteAsync(null);
        Assert.Equal("sudo apt install foo", model.Command);
        Assert.True(model.HasCommand);
        Assert.False(model.IsWorking);
        Assert.Empty(terminal.Sent);
        Assert.DoesNotContain("Unable to locate", handler.Requests[0].Body); // output only when ticked

        model.Command = "sudo apt install -y foo";
        model.PasteCommand.Execute(null);
        model.RunCommand.Execute(null);
        Assert.Equal([("sudo apt install -y foo", false), ("sudo apt install -y foo", true)], terminal.Sent);

        terminal.CanSend = false;
        model.TerminalChanged();
        Assert.False(model.RunCommand.CanExecute(null));
    }

    [Fact]
    public async Task IncludeLastOutputSendsTheTerminalsText()
    {
        var model = await Model();
        model.Request = "why";
        model.IncludeOutput = true;
        handler.Reset(body: FakeAIHandler.Completion("apt update"));
        await model.AskCommand.ExecuteAsync(null);
        Assert.Contains("E: Unable to locate package foo", handler.Requests[0].Body);
    }

    [Fact]
    public async Task FailuresShowAndCancelIsQuiet()
    {
        var model = await Model();
        model.Request = "x";
        handler.Reset(401, "{}");
        await model.AskCommand.ExecuteAsync(null);
        Assert.Equal("The endpoint did not accept the API key.", model.Error);

        handler.Reset(body: FakeAIHandler.Completion("ls"));
        handler.Gate = new TaskCompletionSource();
        var pending = model.AskCommand.ExecuteAsync(null);
        Assert.True(model.IsWorking);
        Assert.Null(model.Error);
        model.Cancel();
        await pending;
        Assert.False(model.IsWorking);
        Assert.Null(model.Error);
        Assert.Equal("", model.Command);
    }

    [Fact]
    public async Task NotSetUp()
    {
        var model = await Model(withKey: false);
        Assert.False(model.IsConfigured);
        var raised = false;
        model.PropertyChanged += (_, e) => raised |= e.PropertyName == nameof(AskAIModel.IsConfigured);
        await model.AI.SaveKey("sk-abc");
        Assert.True(raised);
        Assert.True(model.IsConfigured);
    }
}

public class AISettingsModelTests
{
    readonly FakeAIHandler handler = new();
    readonly MemorySecretStore secrets = new();

    AISettingsModel Settings() => new(new AIAssistant(new MemoryPreferenceStore(), secrets, new HttpClient(handler)));

    [Fact]
    public async Task SaveTestAndRemove()
    {
        var settings = Settings();
        Assert.Equal("Paste your API key", settings.KeyPrompt);
        Assert.False(settings.SaveKeyCommand.CanExecute(null));
        Assert.False(settings.RemoveKeyCommand.CanExecute(null));
        Assert.False(settings.TestCommand.CanExecute(null));
        Assert.False(settings.CanUseAISuggestions);

        settings.KeyText = " sk-abc ";
        await settings.SaveKeyCommand.ExecuteAsync(null);
        Assert.Equal("", settings.KeyText);
        Assert.Equal("sk-abc", Encoding.UTF8.GetString(secrets.Get(AIAssistant.KeyName)!));
        Assert.StartsWith("Saved", settings.KeyPrompt);
        Assert.True(settings.TestCommand.CanExecute(null));
        Assert.True(settings.RemoveKeyCommand.CanExecute(null));
        Assert.True(settings.CanUseAISuggestions);

        handler.Reset(body: FakeAIHandler.Completion("OK"));
        await settings.TestCommand.ExecuteAsync(null);
        Assert.Equal(AISettingsModel.TestPassed, settings.Status);
        Assert.False(settings.StatusIsError);

        handler.Reset(429, "{}");
        await settings.TestCommand.ExecuteAsync(null);
        Assert.True(settings.StatusIsError);
        Assert.Contains("too many requests", settings.Status);

        await settings.RemoveKeyCommand.ExecuteAsync(null);
        Assert.Null(secrets.Get(AIAssistant.KeyName));
        Assert.Null(settings.Status);
        Assert.False(settings.TestCommand.CanExecute(null));
    }

    [Fact]
    public async Task AStoreFailureIsShown()
    {
        var failing = new AISettingsModel(new AIAssistant(new MemoryPreferenceStore(), new FailingSecretStore(), new HttpClient(handler)));
        failing.KeyText = "sk-abc";
        await failing.SaveKeyCommand.ExecuteAsync(null);
        Assert.True(failing.StatusIsError);
        Assert.Equal("Credential store error: denied.", failing.Status);
        Assert.False(failing.AI.HasKey);
        Assert.Equal("sk-abc", failing.KeyText);
    }

    sealed class FailingSecretStore : NetKitty.Core.Ffi.SecretStore
    {
        public byte[]? Get(string key) => throw new NetKitty.Core.Ffi.CoreException.SecretStore("denied");
        public void Set(string key, byte[] value) => throw new NetKitty.Core.Ffi.CoreException.SecretStore("denied");
        public void Delete(string key) => throw new NetKitty.Core.Ffi.CoreException.SecretStore("denied");
    }
}
