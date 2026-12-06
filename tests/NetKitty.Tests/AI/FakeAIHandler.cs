using System.Net;
using System.Text;
using System.Text.Json;

namespace NetKitty.Tests.AI;

/// Answers every request itself, so nothing in these tests can reach a real API.
sealed class FakeAIHandler : HttpMessageHandler
{
    public sealed record Seen(Uri? Url, HttpMethod Method, string? Authorization, string? ContentType, string Body);

    public HttpStatusCode Status = HttpStatusCode.OK;
    public string Body = "";
    public Exception? Fails;
    /// Waits for this before answering, when set.
    public TaskCompletionSource? Gate;
    public readonly List<Seen> Requests = [];

    public void Reset(int status = 200, string body = "")
    {
        Status = (HttpStatusCode)status;
        Body = body;
        Fails = null;
        Gate = null;
        Requests.Clear();
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
        Requests.Add(new Seen(request.RequestUri, request.Method, request.Headers.Authorization?.ToString(),
            request.Content?.Headers.ContentType?.MediaType, body));
        if (Gate is { } gate) await gate.Task.WaitAsync(cancellationToken);
        if (Fails is { } fails) throw fails;
        return new HttpResponseMessage(Status) { Content = new StringContent(Body, Encoding.UTF8) };
    }

    public static string Completion(string content) =>
        """{"id":"x","choices":[{"index":0,"message":{"role":"assistant","content":""" + JsonSerializer.Serialize(content) + "}}]}";
}
