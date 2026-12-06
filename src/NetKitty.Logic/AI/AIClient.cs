using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using NetKitty.Logic.Terminal;

namespace NetKitty.Logic.AI;

// AI, bring your own key: any endpoint that speaks OpenAI's `/chat/completions`, with the
// user's own key, kept in the SecretStore. NetKitty has no AI server of its own.
//
// Nothing is sent until the user asks: a request names the host's system and holds what the
// user typed into the AI box, and the terminal's last output only when they tick the box for
// it. The key goes in the Authorization header and nowhere else: not in errors, not in logs.

public sealed record ChatMessage(string Role, string Content)
{
    public static ChatMessage System(string text) => new("system", text);
    public static ChatMessage User(string text) => new("user", text);
}

public enum AIErrorKind { NoKey, NoModel, BadEndpoint, Http, BadReply, Empty, Network }

/// What went wrong with an AI request, as `AIError` on the Mac. `Message` is the sentence
/// for the UI; it never holds the key.
public sealed class AIException : Exception
{
    public AIErrorKind Kind { get; }
    /// The HTTP status, for `Http`.
    public int Status { get; }
    /// The server's own words for `Http`, or the network failure for `Network`: one line,
    /// cleaned, with the key taken out.
    public string? Detail { get; }

    public AIException(AIErrorKind kind, int status = 0, string? detail = null) : base(Describe(kind, status, detail))
    {
        Kind = kind;
        Status = status;
        Detail = detail;
    }

    public static AIException Http(int status, string? detail) => new(AIErrorKind.Http, status, detail);
    public static AIException NetworkFailure(string detail) => new(AIErrorKind.Network, 0, detail);

    static string Describe(AIErrorKind kind, int status, string? detail) => kind switch
    {
        AIErrorKind.NoKey => "Add an API key in Settings → AI.",
        AIErrorKind.NoModel => "Add a model name in Settings → AI.",
        AIErrorKind.BadEndpoint => "The endpoint must be an https:// address, or http:// on this PC.",
        AIErrorKind.Http when status is 401 or 403 => "The endpoint did not accept the API key.",
        AIErrorKind.Http when status == 404 => "The endpoint or model was not found." + (detail is null ? "" : $" {detail}"),
        AIErrorKind.Http when status == 429 => "The endpoint says too many requests. Try again in a moment.",
        AIErrorKind.Http => $"The endpoint answered {status}." + (detail is null ? "" : $" {detail}"),
        AIErrorKind.BadReply => "The endpoint’s reply was not a chat completion.",
        AIErrorKind.Empty => "The model sent back nothing.",
        _ => $"Could not reach the endpoint: {detail}",
    };
}

public static class AIEndpoint
{
    public const string DefaultUrl = "https://api.openai.com/v1";

    static readonly string[] LocalHosts = ["localhost", "127.0.0.1", "::1", "[::1]"];

    /// `<endpoint>/chat/completions`. HTTPS only, except to this PC, where a local model
    /// server such as Ollama or LM Studio listens on plain HTTP.
    public static Uri ChatUrl(string endpoint)
    {
        var text = endpoint.Trim();
        while (text.EndsWith('/')) text = text[..^1];
        // A query or fragment has no place in a base URL, and would end up in front of the path.
        if (text.Contains('?') || text.Contains('#') || !Uri.TryCreate(text, UriKind.Absolute, out var url))
            throw new AIException(AIErrorKind.BadEndpoint);
        var scheme = url.Scheme.ToLowerInvariant();
        var host = url.Host.ToLowerInvariant();
        if (host.Length == 0 || url.UserInfo.Length > 0 || url.IsFile || url.IsUnc)
            throw new AIException(AIErrorKind.BadEndpoint);
        var local = LocalHosts.Contains(host);
        if (!(scheme == "https" || (scheme == "http" && local))) throw new AIException(AIErrorKind.BadEndpoint);
        if (url.AbsolutePath.EndsWith("/chat/completions", StringComparison.Ordinal)) return url;
        return new Uri(text + "/chat/completions");
    }

    public static bool IsValid(string endpoint)
    {
        try { ChatUrl(endpoint); return true; }
        catch (AIException) { return false; }
    }
}

/// One call to `/chat/completions`, without streaming. The `HttpClient` is the app's; tests
/// give one on a fake handler, so no test ever reaches a real API.
public sealed class AIClient
{
    /// No cookies; redirects drop the Authorization header (.NET does that on its own).
    public static readonly HttpClient SharedHttp = new(new SocketsHttpHandler { UseCookies = false })
    {
        Timeout = System.Threading.Timeout.InfiniteTimeSpan,
    };

    public string Endpoint { get; }
    public string Model { get; }
    readonly string apiKey;
    readonly HttpClient http;
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(45);

    public AIClient(string endpoint, string model, string apiKey, HttpClient? http = null)
    {
        Endpoint = endpoint;
        Model = model;
        this.apiKey = apiKey;
        this.http = http ?? SharedHttp;
    }

    /// Never shows the key.
    public override string ToString() => $"AIClient({Endpoint}, {Model})";

    public async Task<string> Complete(IReadOnlyList<ChatMessage> messages, int maxTokens = 400, CancellationToken cancellation = default)
    {
        var model = Model.Trim(' ');
        if (model.Length == 0) throw new AIException(AIErrorKind.NoModel);
        if (apiKey.Length == 0) throw new AIException(AIErrorKind.NoKey);
        var url = AIEndpoint.ChatUrl(Endpoint);

        var body = new JsonObject
        {
            ["model"] = model,
            ["messages"] = new JsonArray(messages.Select(m => (JsonNode)new JsonObject { ["role"] = m.Role, ["content"] = m.Content }).ToArray()),
            ["temperature"] = 0.2,
            ["max_tokens"] = maxTokens,
            ["stream"] = false,
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(Timeout);
        int status;
        byte[] data;
        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseContentRead, timeout.Token).ConfigureAwait(false);
            status = (int)response.StatusCode;
            data = await response.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellation);
        }
        catch (OperationCanceledException)
        {
            throw AIException.NetworkFailure("The request timed out.");
        }
        catch (Exception error)
        {
            // The exception itself stays here: only its one-line text, with the key out, goes on.
            throw AIException.NetworkFailure(Redact(UntrustedText.SingleLine(error.Message, 300)));
        }

        if (status is < 200 or >= 300)
            throw AIException.Http(status, ErrorDetail(data) is { } detail ? Redact(detail) : null);
        var content = ReadReply(data);
        var trimmed = (content ?? "").Trim();
        if (trimmed.Length == 0) throw new AIException(AIErrorKind.Empty);
        return trimmed;
    }

    /// `choices[0].message.content`, or `choices[0].text`. Throws `BadReply` for anything
    /// that is not a chat completion.
    static string? ReadReply(byte[] data)
    {
        JsonNode? root;
        try { root = JsonNode.Parse(data); }
        catch (JsonException) { throw new AIException(AIErrorKind.BadReply); }
        if (root is not JsonObject reply || reply["choices"] is not JsonArray choices)
            throw new AIException(AIErrorKind.BadReply);
        if (choices.Count == 0) return null;
        if (choices[0] is not JsonObject choice) throw new AIException(AIErrorKind.BadReply);
        var message = choice["message"];
        if (message is not null and not JsonObject) throw new AIException(AIErrorKind.BadReply);
        return OptionalString(message?["content"]) ?? OptionalString(choice["text"]);
    }

    static string? OptionalString(JsonNode? node) => node switch
    {
        null => null,
        JsonValue value when value.TryGetValue(out string? text) => text,
        _ => throw new AIException(AIErrorKind.BadReply),
    };

    /// The `error.message` an OpenAI-style server sends, short and on one line.
    public static string? ErrorDetail(byte[] data)
    {
        try
        {
            if (JsonNode.Parse(data) is JsonObject root && root["error"] is JsonObject error
                && error["message"] is JsonValue value && value.TryGetValue(out string? message) && message is not null)
            {
                var line = UntrustedText.SingleLine(message, 200);
                return line.Length == 0 ? null : line;
            }
        }
        catch (JsonException) { }
        return null;
    }

    /// A server may echo the key back in an error. It never reaches the screen.
    string Redact(string text) => apiKey.Length < 4 ? text : text.Replace(apiKey, "…", StringComparison.Ordinal);
}
