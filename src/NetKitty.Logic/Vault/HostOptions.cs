using NetKitty.Core.Ffi;

namespace NetKitty.Logic.Vault;

// The settings under a host's Show more that need more than a plain field: what Backspace
// sends, the proxy, the environment variables, the charset and the route through jump hosts.

/// What the Backspace key sends on a host. The core stores `del`, `ctrl_h`, or nothing for the
/// default; any other value came from a newer version and is kept as it is.
public readonly record struct BackspaceMode(string Value)
{
    public static readonly BackspaceMode Del = new("del");
    public static readonly BackspaceMode ControlH = new("ctrl_h");
    public static readonly BackspaceMode[] Choices = [Del, ControlH];

    public static BackspaceMode From(string? stored) => stored is null or "del" ? Del : new BackspaceMode(stored);

    /// What goes into `HostRecord.Backspace`: nothing for the default.
    public string? Stored => Value == "del" ? null : Value;

    public string Title => Value switch
    {
        "del" => "DEL (^?)",
        "ctrl_h" => "Ctrl-H (^H)",
        _ => $"{Value} (not known here)",
    };
}

/// The character sets a host can use, as the Mac offers them. UTF-8 is stored as nothing.
public static class Charsets
{
    public const string Utf8 = "UTF-8";

    public static readonly (string Id, string Title)[] Options =
    [
        ("UTF-8", "UTF-8"),
        ("ISO-8859-1", "Western (ISO-8859-1)"),
        ("ISO-8859-15", "Western (ISO-8859-15)"),
        ("Windows-1252", "Western (Windows-1252)"),
        ("ISO-8859-2", "Central European (ISO-8859-2)"),
        ("Windows-1250", "Central European (Windows-1250)"),
        ("KOI8-R", "Cyrillic (KOI8-R)"),
        ("KOI8-U", "Ukrainian (KOI8-U)"),
        ("Windows-1251", "Cyrillic (Windows-1251)"),
        ("ISO-8859-5", "Cyrillic (ISO-8859-5)"),
        ("CP866", "Cyrillic DOS (CP866)"),
        ("ISO-8859-7", "Greek (ISO-8859-7)"),
        ("ISO-8859-9", "Turkish (ISO-8859-9)"),
        ("Mac-Roman", "Mac Roman"),
    ];

    /// The title for a stored value, including one this version does not know.
    public static string Title(string? stored)
    {
        if (stored is null) return "UTF-8";
        foreach (var (id, title) in Options)
            if (string.Equals(id, stored, StringComparison.OrdinalIgnoreCase)) return title;
        return $"{stored} (not known here)";
    }

    /// What goes into `HostRecord.Charset`: nothing for UTF-8.
    public static string? Stored(string? id) => id is null || id == Utf8 ? null : id;
}

public enum ProxyKind { None, Socks5, Http, Other }

/// The host's proxy as the inspector edits it: the port and the optional parts as text.
public sealed record ProxyForm
{
    public ProxyKind Kind { get; init; } = ProxyKind.None;
    /// The stored kind when `Kind` is `Other`, a type a newer version wrote.
    public string? OtherKind { get; init; }
    public string Host { get; init; } = "";
    public string Port { get; init; } = "";
    public string Username { get; init; } = "";
    public string Password { get; init; } = "";
    string extraJson = "";
    /// The record a newer version wrote, kept whole while the user leaves it alone.
    HostProxyRecord? original;

    public ProxyForm() { }

    public ProxyForm(HostProxyRecord? record)
    {
        if (record is null) return;
        (Kind, OtherKind) = record.Kind switch
        {
            "socks5" => (ProxyKind.Socks5, (string?)null),
            "http" => (ProxyKind.Http, null),
            _ => (ProxyKind.Other, record.Kind),
        };
        Host = record.Host;
        Port = record.Port.ToString();
        Username = record.Username ?? "";
        Password = record.Password ?? "";
        extraJson = record.ExtraJson;
        original = record;
    }

    public static string? StoredKind(ProxyKind kind, string? other = null) => kind switch
    {
        ProxyKind.Socks5 => "socks5",
        ProxyKind.Http => "http",
        ProxyKind.Other => other,
        _ => null,
    };

    public static string Title(ProxyKind kind, string? other = null) => kind switch
    {
        ProxyKind.None => "No proxy",
        ProxyKind.Socks5 => "SOCKS5",
        ProxyKind.Http => "HTTP",
        _ => $"{other} (not known here)",
    };

    public static ushort DefaultPort(ProxyKind kind) => kind switch
    {
        ProxyKind.Socks5 => 1080,
        ProxyKind.Http => 8080,
        _ => 0,
    };

    /// Choosing a type fills in its usual port while the port is empty or still the other
    /// type's default.
    public ProxyForm Choose(ProxyKind next)
    {
        var wasDefault = Port.Length == 0 || (ushort.TryParse(Port, out var p) && p == DefaultPort(Kind));
        var form = this with { Kind = next };
        if (next == ProxyKind.None) return form;
        if (wasDefault && DefaultPort(next) != 0) form = form with { Port = DefaultPort(next).ToString() };
        return form;
    }

    public ushort? ParsedPort => ushort.TryParse(Port.Trim(), out var p) && p > 0 ? p : null;

    /// What is missing, for the line under the fields. Null when there is no proxy.
    public string? Problem => Kind switch
    {
        ProxyKind.Socks5 or ProxyKind.Http when Host.Trim().Length == 0 => "Enter the proxy’s address.",
        ProxyKind.Socks5 or ProxyKind.Http when ParsedPort is null => "The proxy’s port is a number from 1 to 65535.",
        _ => null,
    };

    public bool IsComplete => Problem is null;

    /// The record to save. Null for no proxy, and for one that is not complete yet.
    public HostProxyRecord? Record => Kind switch
    {
        ProxyKind.None => null,
        ProxyKind.Other => original,
        _ when !IsComplete || ParsedPort is null => null,
        _ => new HostProxyRecord(
            Kind: StoredKind(Kind)!, Host: Host.Trim(), Port: ParsedPort.Value,
            Username: Username.Trim().Length == 0 ? null : Username.Trim(),
            Password: Password.Length == 0 ? null : Password, ExtraJson: extraJson),
    };

    /// What to save: the draft when it says something whole, and otherwise what was saved
    /// before, so that a half-typed proxy neither drops the saved one nor blocks saving.
    public HostProxyRecord? Resolved(HostProxyRecord? saved) => IsComplete ? Record : saved;
}

/// One row of the environment variables editor.
public sealed record EnvVarRow(Guid Id, string Name, string Value, string ExtraJson)
{
    public EnvVarRow() : this(Guid.NewGuid(), "", "", "") { }

    public static EnvVarRow From(HostEnvVar record) => new(Guid.NewGuid(), record.Name, record.Value, record.ExtraJson);

    /// The core's rule: `[A-Za-z_][A-Za-z0-9_]*`. Anything else could be read by a shell as
    /// more than a name, and saving refuses it.
    public static bool IsValidName(string name) =>
        name.Length > 0 && (char.IsAsciiLetter(name[0]) || name[0] == '_')
        && name.Skip(1).All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    public string TrimmedName => Name.Trim();

    /// Why this row is not saved, or null. An empty row is simply not saved yet.
    public string? Problem
    {
        get
        {
            if (TrimmedName.Length == 0) return Value.Length == 0 ? null : "Give this value a name.";
            return IsValidName(TrimmedName) ? null : "Use letters, digits and _ in a name, not starting with a digit.";
        }
    }

    /// The rows that can be saved, in order. Rows with a problem wait.
    public static HostEnvVar[] Records(IEnumerable<EnvVarRow> rows) =>
        rows.Where(r => r.TrimmedName.Length > 0 && r.Problem is null)
            .Select(r => new HostEnvVar(r.TrimmedName, r.Value, r.ExtraJson)).ToArray();
}

/// The jump hosts in front of a host, in the order they are dialled. It works the route out as
/// the core does, so that the inspector shows what the connection will do: the first jump
/// host's own jump hosts go in front of it, and a loop, a missing host or more than eight hops
/// make the route invalid.
public sealed record HostRoute
{
    public sealed record Hop(string HostId, string Label, string Address, ushort Port);

    public const int MaxHops = 8;

    public IReadOnlyList<Hop> Hops { get; init; } = [];
    /// The proxy the first connection goes through: the host's own, or the first jump host's.
    public HostProxyRecord? Proxy { get; init; }
    /// Why the core would refuse this route, in a sentence.
    public string? Problem { get; init; }

    public bool IsDirect => Hops.Count == 0 && Proxy is null;

    public static HostRoute Resolve(IReadOnlyList<string> jumpIds, string? destinationId, HostProxyRecord? proxy,
        Func<string, HostRecord?> host, Func<HostRecord, bool> hasIdentity)
    {
        var seen = new List<string>();
        if (destinationId is not null) seen.Add(destinationId);
        var records = new List<HostRecord>();

        string? Walk(IReadOnlyList<string> ids)
        {
            for (var position = 0; position < ids.Count; position++)
            {
                var id = ids[position];
                if (host(id) is not { } record) return $"Jump host {position + 1} no longer exists.";
                if (seen.Contains(id)) return $"The route goes through “{record.Label}” twice, so it loops.";
                seen.Add(id);
                if (position == 0 && record.JumpHostIds.Length > 0 && Walk(record.JumpHostIds) is { } problem) return problem;
                records.Add(record);
                if (records.Count > MaxHops) return $"A route can have at most {MaxHops} jump hosts.";
            }
            return null;
        }

        var problem = Walk(jumpIds);
        if (problem is null && records.FirstOrDefault(r => !hasIdentity(r)) is { } lonely)
            problem = $"Jump host “{lonely.Label}” has no username. Give it credentials first.";
        return new HostRoute
        {
            Problem = problem,
            Hops = records.Take(MaxHops).Select(r => new Hop(r.ItemId(), r.Label, r.Address, r.Port)).ToList(),
            Proxy = proxy ?? records.FirstOrDefault()?.Proxy,
        };
    }

    /// The hosts that can be added as a jump host: any saved host other than this one and those
    /// already on the list, by name.
    public static List<HostRecord> Candidates(string? hostId, IReadOnlyCollection<string> chosen, IEnumerable<HostRecord> hosts) =>
        hosts.Where(h => h.Id is not null && h.Id != hostId && !chosen.Contains(h.ItemId()))
            .OrderBy(h => h.Label, NaturalComparer.Instance).ToList();
}

public sealed partial class VaultModel
{
    /// The route to a host as the vault stands now.
    public HostRoute Route(IReadOnlyList<string> jumpIds, string? destinationId, HostProxyRecord? proxy) =>
        HostRoute.Resolve(jumpIds, destinationId, proxy, id => Host(id), h => ResolvedIdentity(h) is not null);
}
