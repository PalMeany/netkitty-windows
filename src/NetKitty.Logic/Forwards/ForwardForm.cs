using NetKitty.Core.Ffi;
using NetKitty.Logic.Vault;

namespace NetKitty.Logic.Forwards;

public enum ForwardKind { Local, Remote, Dynamic }

/// The fields of the form, in the order they are filled in.
public enum ForwardField { Label, Host, BindAddress, BindPort, DestAddress, DestPort }

/// The wizard's steps: the kind of forwarding, then the fields.
public enum WizardStep { Kind, Details }

/// The port forward editor's rules, apart from the view: what each kind needs, and how a rule
/// reads in a list.
public static class ForwardForm
{
    public static string Title(this ForwardKind kind) => kind.ToString();

    /// The letter on the card, as Termius marks rules.
    public static string Letter(this ForwardKind kind) => kind.ToString()[..1];

    public static ForwardKind KindOf(PortForwardRecord record) => record.Kind switch
    {
        "remote" => ForwardKind.Remote,
        "dynamic" => ForwardKind.Dynamic,
        _ => ForwardKind.Local,
    };

    public static bool IsLoopback(string address) =>
        address.Trim().ToLowerInvariant() is "127.0.0.1" or "::1" or "localhost";

    static bool IsPort(string text) => ushort.TryParse(text.Trim(), out var port) && port > 0;

    /// What is wrong with each field, for the message under it. Empty when the rule can be saved.
    public static IReadOnlyDictionary<ForwardField, string> Problems(ForwardKind kind, string label, string hostId,
        string bindAddress, string bindPort, string destAddress, string destPort)
    {
        var found = new Dictionary<ForwardField, string>();
        if (label.Trim().Length == 0) found[ForwardField.Label] = "Give the rule a label.";
        if (hostId.Length == 0) found[ForwardField.Host] = "Pick the host to forward through.";
        if (bindAddress.Trim().Length == 0) found[ForwardField.BindAddress] = "Enter a bind address.";
        // The SOCKS proxy has no password, so anyone who can reach it uses the host.
        else if (kind == ForwardKind.Dynamic && !IsLoopback(bindAddress))
            found[ForwardField.BindAddress] = "A SOCKS proxy has no password, so keep it on 127.0.0.1.";
        if (!IsPort(bindPort)) found[ForwardField.BindPort] = "The port to listen on is a number from 1 to 65535.";
        if (kind == ForwardKind.Dynamic) return found;
        if (destAddress.Trim().Length == 0) found[ForwardField.DestAddress] = "Enter the destination address.";
        if (!IsPort(destPort)) found[ForwardField.DestPort] = "The destination port is a number from 1 to 65535.";
        return found;
    }

    /// Why the rule can't be saved yet: the first field's problem, or null.
    public static string? Problem(ForwardKind kind, string label, string hostId, string bindAddress, string bindPort,
        string destAddress, string destPort)
    {
        var found = Problems(kind, label, hostId, bindAddress, bindPort, destAddress, destPort);
        foreach (var field in Enum.GetValues<ForwardField>())
            if (found.TryGetValue(field, out var problem)) return problem;
        return null;
    }

    /// Rules whose label, host or route hold every word of the query, by label A–z or Z–a.
    public static List<PortForwardRecord> Filter(IEnumerable<PortForwardRecord> records, string query, HostSort sort,
        Func<string, string> hostLabel) =>
        VaultListing.Sorted(
            records.Where(r => Words.MatchesAll(query, r.Label, hostLabel(r.HostId), Route(r))),
            sort, r => r.Label, r => r.ItemId());

    /// "127.0.0.1:8080 → db:5432", for a card.
    public static string Route(PortForwardRecord record)
    {
        var bind = $"{record.BindAddress}:{record.BindPort}";
        return KindOf(record) == ForwardKind.Dynamic
            ? $"SOCKS on {bind}"
            : $"{bind} → {record.DestAddress ?? ""}:{record.DestPort?.ToString() ?? ""}";
    }
}

public enum NodeRole { ThisPc, Host, Destination, Anywhere }

public sealed record ForwardNode(NodeRole Role, string Title, string Caption, bool Listens);

public sealed record ForwardLink(string Label, bool IsTunnel);

/// Three nodes left to right with a link between each pair. Traffic goes the way `FlowsRight`
/// says: Local and Dynamic left to right, Remote right to left.
public sealed record ForwardDiagram(IReadOnlyList<ForwardNode> Nodes, IReadOnlyList<ForwardLink> Links, bool FlowsRight, string Spoken);

/// The New Rule wizard, as Termius has it: first the kind of forwarding with a picture of where
/// the traffic goes, then the fields. This is what the picture and the steps say; the view only
/// draws it.
public static class ForwardWizard
{
    public static int Number(this WizardStep step) => (int)step + 1;
    public const int StepCount = 2;

    /// One plain sentence or two under the picture.
    public static string Summary(ForwardKind kind) => kind switch
    {
        ForwardKind.Local => "Reach a service the host can see as if it ran on this PC. Apps here connect to a local port, and the host passes the traffic on.",
        ForwardKind.Remote => "Let the server reach a service on this PC or your network. The server listens on a port and sends what arrives back through the tunnel.",
        _ => "Use the host as a SOCKS proxy. Point a browser or an app at the local port, and its traffic leaves from the host.",
    };

    /// The picture for a kind, with the addresses typed so far, so it follows the form.
    public static ForwardDiagram Diagram(ForwardKind kind, string? hostLabel, string bindAddress, string bindPort,
        string destAddress, string destPort)
    {
        var host = string.IsNullOrWhiteSpace(hostLabel) ? null : hostLabel.Trim();
        var listen = Endpoint(bindAddress, bindPort, "a port");
        var target = Endpoint(destAddress, destPort, "an address");
        var hostNode = new ForwardNode(NodeRole.Host, host ?? "SSH host",
            kind == ForwardKind.Remote ? $"Listens on {listen}" : "Passes it on", kind == ForwardKind.Remote);
        return kind switch
        {
            ForwardKind.Local => new ForwardDiagram(
                [new ForwardNode(NodeRole.ThisPc, "This PC", $"Listens on {listen}", true), hostNode,
                 new ForwardNode(NodeRole.Destination, "Destination", target, false)],
                [new ForwardLink("SSH", true), new ForwardLink("", false)], true,
                $"Apps on this PC connect to {listen}. The traffic goes through {host ?? "the host"} to {target}."),
            ForwardKind.Remote => new ForwardDiagram(
                [new ForwardNode(NodeRole.Destination, "Destination", target, false),
                 new ForwardNode(NodeRole.ThisPc, "This PC", "Passes it on", false), hostNode],
                [new ForwardLink("", false), new ForwardLink("SSH", true)], false,
                $"{host ?? "The host"} listens on {listen}. The traffic comes back to this PC and goes on to {target}."),
            _ => new ForwardDiagram(
                [new ForwardNode(NodeRole.ThisPc, "This PC", $"SOCKS on {listen}", true), hostNode,
                 new ForwardNode(NodeRole.Anywhere, "Any address", "Wherever apps ask", false)],
                [new ForwardLink("SSH", true), new ForwardLink("", false)], true,
                $"A SOCKS proxy on {listen}. Apps that use it reach any address from {host ?? "the host"}."),
        };
    }

    /// `127.0.0.1:8080`, `:8080` with no address, the fallback with no port.
    static string Endpoint(string address, string port, string fallback)
    {
        address = address.Trim();
        port = port.Trim();
        if (port.Length == 0) return address.Length == 0 ? fallback : $"a port on {address}";
        var shown = address.Contains(':') ? $"[{address}]" : address;
        return $"{shown}:{port}";
    }
}
