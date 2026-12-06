using System.Net.Http;
using System.Text.Json.Nodes;
using NetKitty.Logic.AI;
using Xunit;

namespace NetKitty.Tests.AI;

public class AIClientTests
{
    const string Key = "sk-test-0123456789";
    readonly FakeAIHandler handler = new();

    AIClient Client(string endpoint = "https://llm.example/v1", string model = "m-1", string key = Key) =>
        new(endpoint, model, key, new HttpClient(handler));

    [Fact]
    public async Task SendsAChatCompletionAndReadsTheReply()
    {
        handler.Reset(body: FakeAIHandler.Completion("  df -h\n"));
        var reply = await Client().Complete([ChatMessage.System("s"), ChatMessage.User("disk space")], 50);
        Assert.Equal("df -h", reply);
        var seen = Assert.Single(handler.Requests);
        Assert.Equal("https://llm.example/v1/chat/completions", seen.Url?.AbsoluteUri);
        Assert.Equal(HttpMethod.Post, seen.Method);
        Assert.Equal($"Bearer {Key}", seen.Authorization);
        Assert.Equal("application/json", seen.ContentType);
        var body = (JsonObject)JsonNode.Parse(seen.Body)!;
        Assert.Equal("m-1", (string?)body["model"]);
        Assert.Equal(50, (int?)body["max_tokens"]);
        Assert.False((bool?)body["stream"]);
        Assert.Equal(0.2, (double?)body["temperature"]);
        var messages = (JsonArray)body["messages"]!;
        Assert.Equal("""[{"role":"system","content":"s"},{"role":"user","content":"disk space"}]""", messages.ToJsonString());
    }

    [Fact]
    public async Task ReadsTheOlderTextFieldToo()
    {
        handler.Reset(body: """{"choices":[{"text":"uptime"}]}""");
        Assert.Equal("uptime", await Client().Complete([ChatMessage.User("x")]));
    }

    [Fact]
    public async Task ErrorsSayWhatWentWrongAndNeverShowTheKey()
    {
        handler.Reset(400, """{"error":{"message":"bad key sk-test-0123456789\u001b[31m"}}""");
        var error = await Assert.ThrowsAsync<AIException>(() => Client().Complete([ChatMessage.User("x")]));
        Assert.Equal(AIErrorKind.Http, error.Kind);
        Assert.Equal(400, error.Status);
        Assert.Equal("bad key …[31m", error.Detail);
        Assert.DoesNotContain(Key, error.Message);
        Assert.DoesNotContain(Key, error.ToString());

        handler.Reset(401, "{}");
        error = await Assert.ThrowsAsync<AIException>(() => Client().Complete([ChatMessage.User("x")]));
        Assert.Equal((AIErrorKind.Http, 401, (string?)null), (error.Kind, error.Status, error.Detail));
        Assert.Equal("The endpoint did not accept the API key.", error.Message);

        handler.Reset(404, """{"error":{"message":"model m-1 does not exist"}}""");
        error = await Assert.ThrowsAsync<AIException>(() => Client().Complete([ChatMessage.User("x")]));
        Assert.Equal("The endpoint or model was not found. model m-1 does not exist", error.Message);

        handler.Reset(200, "<html>");
        Assert.Equal(AIErrorKind.BadReply, (await Assert.ThrowsAsync<AIException>(() => Client().Complete([ChatMessage.User("x")]))).Kind);

        handler.Reset(200, """{"choices":[{"message":{"content":42}}]}""");
        Assert.Equal(AIErrorKind.BadReply, (await Assert.ThrowsAsync<AIException>(() => Client().Complete([ChatMessage.User("x")]))).Kind);

        handler.Reset(200, FakeAIHandler.Completion("   "));
        Assert.Equal(AIErrorKind.Empty, (await Assert.ThrowsAsync<AIException>(() => Client().Complete([ChatMessage.User("x")]))).Kind);

        handler.Reset(200, """{"choices":[]}""");
        Assert.Equal(AIErrorKind.Empty, (await Assert.ThrowsAsync<AIException>(() => Client().Complete([ChatMessage.User("x")]))).Kind);
    }

    [Fact]
    public async Task NetworkFailureHidesTheKey()
    {
        handler.Reset();
        handler.Fails = new HttpRequestException($"No such host is known. {Key}");
        var error = await Assert.ThrowsAsync<AIException>(() => Client().Complete([ChatMessage.User("x")]));
        Assert.Equal(AIErrorKind.Network, error.Kind);
        Assert.DoesNotContain(Key, error.Message);
        Assert.Null(error.InnerException);
    }

    [Fact]
    public async Task ATimeoutIsANetworkFailureAndACancelIsACancel()
    {
        handler.Reset(body: FakeAIHandler.Completion("x"));
        handler.Gate = new TaskCompletionSource();
        var slow = new AIClient("https://llm.example/v1", "m", Key, new HttpClient(handler)) { Timeout = TimeSpan.FromMilliseconds(50) };
        var error = await Assert.ThrowsAsync<AIException>(() => slow.Complete([ChatMessage.User("x")]));
        Assert.Equal(AIErrorKind.Network, error.Kind);

        using var cancel = new CancellationTokenSource();
        var pending = Client().Complete([ChatMessage.User("x")], cancellation: cancel.Token);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
    }

    [Fact]
    public async Task NothingIsSentWithoutAKeyOrModel()
    {
        Assert.Equal(AIErrorKind.NoKey, (await Assert.ThrowsAsync<AIException>(() => Client(key: "").Complete([ChatMessage.User("x")]))).Kind);
        Assert.Equal(AIErrorKind.NoModel, (await Assert.ThrowsAsync<AIException>(() => Client(model: " ").Complete([ChatMessage.User("x")]))).Kind);
        Assert.Equal(AIErrorKind.BadEndpoint, (await Assert.ThrowsAsync<AIException>(() => Client(endpoint: "http://llm.example").Complete([ChatMessage.User("x")]))).Kind);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public void Endpoints()
    {
        Assert.Equal("https://api.openai.com/v1/chat/completions", AIEndpoint.ChatUrl("https://api.openai.com/v1").AbsoluteUri);
        Assert.Equal("https://x.example/v1/chat/completions", AIEndpoint.ChatUrl(" https://x.example/v1/ ").AbsoluteUri);
        Assert.Equal("https://x.example/openai/chat/completions", AIEndpoint.ChatUrl("https://x.example/openai/chat/completions").AbsoluteUri);
        Assert.Equal("http://localhost:11434/v1/chat/completions", AIEndpoint.ChatUrl("http://localhost:11434/v1").AbsoluteUri);
        Assert.Equal("127.0.0.1", AIEndpoint.ChatUrl("http://127.0.0.1:1234/v1").Host);
        Assert.Equal("[::1]", AIEndpoint.ChatUrl("http://[::1]:1234/v1").Host);
        Assert.Equal("https://x.example/chat/completions", AIEndpoint.ChatUrl("https://x.example").AbsoluteUri);
        foreach (var bad in new[] { "http://llm.example/v1", "ftp://x.example", "api.openai.com/v1", "", "https://user:pw@x.example/v1",
                     "https://x.example/v1?key=1", "https://x.example/v1#a", "/v1", "file:///etc/passwd" })
        {
            Assert.Throws<AIException>(() => AIEndpoint.ChatUrl(bad));
            Assert.False(AIEndpoint.IsValid(bad), bad);
        }
    }
}
