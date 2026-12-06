using System.Globalization;
using NetKitty.Core.Ffi;

namespace NetKitty.Logic.Terminal;

/// What happened while connecting, step by step, for the connection screen, as
/// `ConnectionLog` on the Mac. It holds no secrets: only stages, the target and messages
/// that are already shown to the user. Immutable, so a model can expose it as one property.
public sealed record ConnectionLog
{
    /// How far an attempt got. The connection screen draws it as a line of steps.
    public enum Stage { Connecting, Verifying, Authenticating, Opening, Done }

    public enum Kind { Info, Waiting, Success, Warning, Failure }

    public sealed record Entry(int Id, DateTimeOffset Date, Kind Kind, string Text);

    /// The newest entries win when an attempt goes on for a long time.
    public const int Limit = 200;

    public IReadOnlyList<Entry> Entries { get; private init; } = [];
    public Stage CurrentStage { get; private init; } = Stage.Connecting;
    public bool Failed { get; private init; }

    public static readonly ConnectionLog Empty = new();

    /// A fresh attempt. The log of the last one is dropped.
    public static ConnectionLog Begin(string? target, DateTimeOffset now) =>
        Empty.Add(Kind.Info, "Starting a new connection" + (target is null ? "" : $" to {target}"), now);

    /// `hop` names who asks when the route has jump hosts, such as "Jump host 1 · bastion".
    public ConnectionLog NewHostKey(string fingerprint, string? hop, DateTimeOffset now) =>
        Advance(Stage.Verifying).Add(Kind.Waiting, $"{(hop is null ? "The host is not known yet" : $"{hop} is not known yet")}. Its key is {fingerprint}", now);

    public ConnectionLog HostKeyAnswered(bool trusted, DateTimeOffset now) =>
        Add(trusted ? Kind.Success : Kind.Failure, trusted ? "The key is trusted" : "The key was not trusted", now);

    public ConnectionLog AuthPrompt(string asking, string? hop, DateTimeOffset now) =>
        Advance(Stage.Authenticating).Add(Kind.Waiting, $"{hop ?? "The server"} asks for {asking}", now);

    /// What the core noted: each hop, the proxy, and anything the server refused. Its text
    /// can name what the server sent, so it is kept to one plain line.
    public ConnectionLog Core(ConnectionLogEntry entry, DateTimeOffset now)
    {
        var text = UntrustedText.SingleLine(entry.Message, 300);
        return text.Length == 0 ? this : Add(entry.Level == ConnectionLogLevel.Warning ? Kind.Warning : Kind.Info, text, now);
    }

    public IReadOnlyList<string> Warnings => Entries.Where(e => e.Kind == Kind.Warning).Select(e => e.Text).ToList();

    public ConnectionLog Connected(DateTimeOffset now) => Advance(Stage.Opening).Add(Kind.Success, "Connected and signed in", now);
    public ConnectionLog Opening(string what, DateTimeOffset now) => Advance(Stage.Opening).Add(Kind.Info, $"Opening {what}", now);
    public ConnectionLog Opened(string what, DateTimeOffset now) => Advance(Stage.Done).Add(Kind.Success, $"{what} is ready", now);
    public ConnectionLog Cancelled(DateTimeOffset now) => Add(Kind.Info, "Cancelled", now);
    public ConnectionLog Fail(string message, DateTimeOffset now) => (this with { Failed = true }).Add(Kind.Failure, message, now);

    /// The log as text, one line per step with its time, for Copy logs. It holds what the
    /// screen shows and nothing more.
    public string PlainText(TimeZoneInfo? zone = null) => string.Join("\n", Entries.Select(entry =>
    {
        var mark = entry.Kind switch
        {
            Kind.Waiting => "…", Kind.Success => "✓", Kind.Warning => "!", Kind.Failure => "✗", _ => " ",
        };
        var local = TimeZoneInfo.ConvertTime(entry.Date, zone ?? TimeZoneInfo.Local);
        return $"{local.ToString("HH:mm:ss", CultureInfo.InvariantCulture)} {mark} {entry.Text}";
    }));

    ConnectionLog Advance(Stage next) => next > CurrentStage ? this with { CurrentStage = next } : this;

    ConnectionLog Add(Kind kind, string text, DateTimeOffset now)
    {
        var id = Entries.Count == 0 ? 0 : Entries[^1].Id + 1;
        var entries = Entries.Append(new Entry(id, now, kind, text));
        if (Entries.Count + 1 > Limit) entries = entries.Skip(Entries.Count + 1 - Limit);
        return this with { Entries = entries.ToList() };
    }
}
