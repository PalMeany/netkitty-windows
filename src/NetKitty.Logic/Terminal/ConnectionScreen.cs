using NetKitty.Core.Ffi;

namespace NetKitty.Logic.Terminal;

/// What the connecting screen draws for a pane, as `ConnectionProgressView` on the Mac: the
/// host, the line of steps, the step log, the failure and the question being asked. Pure,
/// so the view only lays it out.
public static class ConnectionScreen
{
    public enum StepState { Pending, Current, Done, Failed }

    public sealed record Step(string Title, string Glyph, StepState State, string AutomationId);

    /// Segoe Fluent Icons glyphs, as the Mac uses SF Symbols.
    public static class Glyphs
    {
        public const string Globe = "";
        public const string Key = "";
        public const string Lock = "";
        public const string Terminal = "";
        public const string Fail = "";
        public const string Check = "";
        public const string Waiting = "";
        public const string Warning = "";
        public const string Dot = "";
        public const string Shield = "";
        public const string Server = "";
        public const string Route = "";
    }

    static readonly (string Title, string Glyph, string Id)[] Steps =
    [
        ("Connect", Glyphs.Globe, "stepConnect"),
        ("Host key", Glyphs.Key, "stepHostKey"),
        ("Sign in", Glyphs.Lock, "stepSignIn"),
        ("Open", Glyphs.Terminal, "stepOpen"),
    ];

    static int Index(ConnectionLog.Stage stage) => stage switch
    {
        ConnectionLog.Stage.Connecting => 0,
        ConnectionLog.Stage.Verifying => 1,
        ConnectionLog.Stage.Authenticating => 2,
        ConnectionLog.Stage.Opening => 3,
        _ => 4,
    };

    /// The four steps, as far as the log got. A failure marks the step it happened at.
    public static IReadOnlyList<Step> StepsFor(ConnectionLog log, bool failed)
    {
        var current = Index(log.CurrentStage);
        return Steps.Select((s, i) => new Step(s.Title, failed && i == Math.Min(current, 3) ? Glyphs.Fail : s.Glyph,
            i < current ? StepState.Done
            : i == Math.Min(current, 3) ? (failed ? StepState.Failed : current >= 4 ? StepState.Done : StepState.Current)
            : StepState.Pending, s.Id)).ToList();
    }

    public static string LogGlyph(ConnectionLog.Kind kind) => kind switch
    {
        ConnectionLog.Kind.Waiting => Glyphs.Waiting,
        ConnectionLog.Kind.Success => Glyphs.Check,
        ConnectionLog.Kind.Warning => Glyphs.Warning,
        ConnectionLog.Kind.Failure => Glyphs.Fail,
        _ => Glyphs.Dot,
    };

    /// The letter on the host's badge.
    public static string Initial(string label)
    {
        var trimmed = label.Trim();
        return trimmed.Length == 0 ? "?" : char.ToUpperInvariant(trimmed[0]).ToString();
    }

    /// "SSH 192.0.2.11:22" under the host's name.
    public static string Subtitle(TerminalSessionModel pane)
    {
        if (pane.Pool.Vault.Host(pane.HostId) is { } host) return host.ConnectionSummary();
        if (pane.Pool.Vault.SerialHost(pane.HostId) is { } serial) return $"Serial {serial.Path} at {serial.BaudRate}";
        return pane.Transport switch
        {
            SessionTransport.Telnet => "Telnet",
            SessionTransport.Serial => "Serial",
            SessionTransport.Local => "A shell on this PC",
            _ => "SSH",
        };
    }

    /// The time column of a log line.
    public static string Time(ConnectionLog.Entry entry) => entry.Date.ToLocalTime().ToString("HH:mm:ss");

    // ---- Questions ----

    public const string NewHostTitle = "First connection to this host";
    public const string NewHostBody =
        "NetKitty has not seen this host before, so it can’t tell whether this is the real server. " +
        "Compare the fingerprint with one you got from a trusted source.";
    public const string ServerTextLabel = "From the server, not from NetKitty";
    public const string ServerQuestionsLabel = "The questions below come from the server";
    public const string NothingToAsk = "The server has nothing to ask. Continue when you’ve read this.";

    public const string ChangedTitle = "The host key has changed";
    public const string ChangedBody =
        "The server presented a different key from the one you trusted. This can mean someone is intercepting " +
        "the connection. It can also mean the server was reinstalled. NetKitty has not connected.";
    public const string ChangedAdvice = "Only replace the key if the server’s administrator confirms this one.";
    public const string ReplaceConfirm = "The new key is trusted on all your devices from now on.";

    public static string Place(string host, ushort port) => $"{host}, port {port}";

    /// "deploy@192.0.2.16" on the sign-in card.
    public static string AuthTarget(AuthPromptRequest request) =>
        $"{request.Username}@{(request.Port == 22 ? request.Host : $"{request.Host}:{request.Port}")}";

    /// A field's label, from the server, as one plain line.
    public static string FieldLabel(AuthPromptRequest request, AuthPromptField field)
    {
        var label = UntrustedText.SingleLine(field.Text, 200);
        return label.Length > 0 ? label : request.Kind == AuthPromptKind.Password ? "Password" : "Answer";
    }

    /// The server's name and instructions, cleaned, or null when it sent none.
    public static (string? Name, string? Instructions) ServerText(AuthPromptRequest request)
    {
        var name = UntrustedText.Cleaned(request.Name, 200);
        var instructions = UntrustedText.Cleaned(request.Instructions);
        return (name.Length > 0 ? name : null, instructions.Length > 0 ? instructions : null);
    }
}
