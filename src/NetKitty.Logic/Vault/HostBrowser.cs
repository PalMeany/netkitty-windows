using NetKitty.Core.Ffi;

namespace NetKitty.Logic.Vault;

/// What the Hosts screen shows, as Termius lays it out: the groups inside the open group, then
/// the hosts directly in it. A search or a tag filter looks through the whole subtree and
/// shows hosts only.
public sealed record HostListing(
    IReadOnlyList<GroupRecord> Groups, IReadOnlyList<HostRecord> Hosts, IReadOnlyList<SerialHostRecord> Serials)
{
    public bool IsEmpty => Groups.Count == 0 && Hosts.Count == 0 && Serials.Count == 0;
}

public sealed partial class VaultModel
{
    public HostListing Listing(string? groupId, string search, IReadOnlySet<string>? tags = null, HostSort sort = HostSort.NameAscending)
    {
        tags ??= new HashSet<string>();
        var filtering = search.Trim().Length > 0 || tags.Count > 0;
        List<HostRecord> hosts;
        List<GroupRecord> groups = [];
        if (filtering)
        {
            hosts = HostsIn(groupId, search);
            if (tags.Count > 0) hosts = hosts.Where(h => h.Tags.Any(tags.Contains)).ToList();
        }
        else
        {
            groups = ChildGroups(groupId);
            var parent = Group(groupId)?.Id;
            hosts = Hosts.Where(h => Group(h.GroupId)?.Id == parent).ToList();
        }
        return new HostListing(
            VaultListing.Sorted(groups, sort, g => g.Name, g => g.ItemId()),
            VaultListing.Sorted(hosts, sort, h => h.Label, h => h.ItemId()),
            VaultListing.Sorted(SerialsIn(groupId, search, tags, filtering), sort, s => s.Label, s => s.ItemId()));
    }

    /// Serial connections in the open group, or in its subtree while searching.
    List<SerialHostRecord> SerialsIn(string? groupId, string search, IReadOnlySet<string> tags, bool subtree)
    {
        IEnumerable<SerialHostRecord> found = SerialHosts;
        if (subtree)
        {
            if (groupId is not null) found = found.Where(s => IsInside(s.GroupId, groupId));
        }
        else
        {
            var parent = Group(groupId)?.Id;
            found = found.Where(s => Group(s.GroupId)?.Id == parent);
        }
        if (tags.Count > 0) found = found.Where(s => s.Tags.Any(tags.Contains));
        var terms = search.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return found.Where(s =>
        {
            var text = string.Join(' ', new[] { s.Label, s.Path, "serial" }.Concat(s.Tags));
            return terms.All(t => text.Contains(t, StringComparison.CurrentCultureIgnoreCase));
        }).ToList();
    }

    /// Hosts in a group and all its subgroups.
    public int HostCount(string groupId) => HostsIn(groupId, "").Count;

    /// "1 Host", "4 Hosts", as the group cards say it.
    public string GroupSubtitle(string groupId)
    {
        var count = HostCount(groupId);
        return count == 1 ? "1 Host" : $"{count} Hosts";
    }

    /// The groups from the top down to this one, for the breadcrumbs.
    public List<GroupRecord> GroupPath(string? groupId)
    {
        var path = new List<GroupRecord>();
        var seen = new HashSet<string>();
        var current = Group(groupId);
        while (current?.Id is { } id && seen.Add(id))
        {
            path.Insert(0, current);
            current = Group(current.ParentId);
        }
        return path;
    }

    public List<string> AllTags => VaultListing.AllTags(Hosts, h => h.Tags);

    /// The card's second line: protocol and user, as Termius shows it. Telnet signs in at the
    /// server's prompt, so it has no user here.
    public string Subtitle(HostRecord host)
    {
        var proto = host.Proto();
        var user = proto.UsesCredentials ? ResolvedIdentity(host)?.Username : null;
        return string.Join(", ", new[] { proto.Short, user }.Where(p => !string.IsNullOrEmpty(p)));
    }
}

/// What someone typed into the omnibox when it is an address rather than a search: `host`,
/// `user@host`, `user@host:port`, or an `ssh` command line.
public sealed record QuickConnectTarget
{
    public enum TargetKind { Ssh, Telnet, Mosh }

    /// One `-J` entry: `[user@]host[:port]`.
    public sealed record Jump(string? Username, string Host, ushort Port = 22)
    {
        public string Label => new QuickConnectTarget { Username = Username, Host = Host, Port = Port }.Label;
    }

    public string? Username { get; init; }
    public required string Host { get; init; }
    public ushort Port { get; init; } = 22;
    /// `-i`: a private key file to sign in with, as typed.
    public string? KeyPath { get; init; }
    /// `-J`: the jump hosts to go through, in order. Each must be a saved host.
    public IReadOnlyList<Jump> Jumps { get; init; } = [];
    /// `-A`: forward the local agent to the host.
    public bool AgentForwarding { get; init; }
    /// `telnet host [port]` and `mosh [user@]host` connect with those instead of SSH.
    public TargetKind Kind { get; init; } = TargetKind.Ssh;

    public bool Equals(QuickConnectTarget? other) =>
        other is not null && Username == other.Username && Host == other.Host && Port == other.Port
        && KeyPath == other.KeyPath && Jumps.SequenceEqual(other.Jumps)
        && AgentForwarding == other.AgentForwarding && Kind == other.Kind;

    public override int GetHashCode() => HashCode.Combine(Username, Host, Port, Kind);

    /// `ssh user@host`, `user@host:port`, `host.example.com`, with `-p`, `-l`, `-i`, `-A` and
    /// `-J`. A bare name such as `nas` counts only after `ssh`, or when `allowsBareName` says
    /// the caller found no saved host by that name. Any other option makes it not a target, so
    /// nothing typed here can run a command on this PC.
    public static QuickConnectTarget? Parse(string text, bool allowsBareName = false)
    {
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (words.FirstOrDefault() == "telnet") return ParseTelnet(words.Skip(1).ToList());
        if (words.FirstOrDefault() == "mosh") return ParseMosh(words.Skip(1).ToList());
        var bareNames = allowsBareName;
        if (words.FirstOrDefault() == "ssh")
        {
            words.RemoveAt(0);
            bareNames = true;
        }
        ushort? port = null;
        string? keyPath = null;
        string? destination = null;
        List<Jump>? jumps = null;
        var agent = false;
        var index = 0;
        while (index < words.Count)
        {
            var word = words[index];
            if (word == "-A")
            {
                agent = true;
                index++;
                continue;
            }
            if (word == "-J" && index + 1 < words.Count && jumps is null)
            {
                jumps = ParseJumps(words[index + 1]);
                if (jumps is null) return null;
                index += 2;
                continue;
            }
            if (word == "-i" && index + 1 < words.Count && keyPath is null)
            {
                keyPath = words[index + 1];
                index += 2;
                continue;
            }
            if (word == "-p" && index + 1 < words.Count)
            {
                if (!ushort.TryParse(words[index + 1], out var p)) return null;
                port = p;
                index += 2;
                continue;
            }
            if (word == "-l" && index + 1 < words.Count && destination is null)
            {
                destination = words[index + 1] + "@";
                index += 2;
                continue;
            }
            if (word.StartsWith('-')) return null;
            if (destination is not null && destination.EndsWith('@')) destination += word;
            else if (destination is null) destination = word;
            else return null;
            index++;
        }
        if (destination is null || Address(destination, bareNames) is not { } target) return null;
        if (port is { } chosen)
        {
            if (chosen == 0) return null;
            target = target with { Port = chosen };
        }
        return target with { KeyPath = keyPath, Jumps = jumps ?? [], AgentForwarding = agent };
    }

    /// `telnet host [port]`. `host:port` works too. Telnet signs in at the server's prompt,
    /// so a user name is not taken.
    static QuickConnectTarget? ParseTelnet(List<string> words)
    {
        if (words.Count is < 1 or > 2 || words[0].Contains('@') || Address(words[0], true) is not { } target) return null;
        var word = words[0];
        var hasPort = word.StartsWith('[') ? word.Contains("]:") : word.Count(c => c == ':') == 1;
        ushort? typedPort = hasPort ? target.Port : null;
        if (words.Count == 2)
        {
            if (typedPort is not null || !ushort.TryParse(words[1], out var port) || port == 0) return null;
            target = target with { Port = port };
        }
        else
        {
            target = target with { Port = typedPort ?? HostRecordExtensions.DefaultTelnetPort };
        }
        return target with { Kind = TargetKind.Telnet };
    }

    /// `mosh [user@]host`. Options are not taken, so nothing typed here can run a command.
    static QuickConnectTarget? ParseMosh(List<string> words)
    {
        if (words.Count != 1 || words[0].StartsWith('-') || (words[0].Contains(':') && !words[0].StartsWith('['))) return null;
        if (Address(words[0], true) is not { Port: 22 } target) return null;
        return target with { Kind = TargetKind.Mosh };
    }

    /// `a,b:2222,user@c`: each as a destination is written. Bare names count.
    static List<Jump>? ParseJumps(string text)
    {
        var parts = text.Split(',');
        var jumps = new List<Jump>();
        foreach (var part in parts)
        {
            if (Address(part, true) is not { } target) return null;
            jumps.Add(new Jump(target.Username, target.Host, target.Port));
        }
        return jumps;
    }

    /// `[user@]host[:port]`, with IPv6 in brackets.
    static QuickConnectTarget? Address(string text, bool bareNames)
    {
        var rest = text;
        ushort? port = null;
        if (rest.Length == 0) return null;
        string? username = null;
        var at = rest.LastIndexOf('@');
        if (at >= 0)
        {
            username = rest[..at];
            rest = rest[(at + 1)..];
            if (username.Length == 0) return null;
        }
        var close = rest.IndexOf(']');
        if (rest.StartsWith('[') && close > 0)
        {
            var inner = rest[1..close];
            var tail = rest[(close + 1)..];
            if (tail.StartsWith(':'))
            {
                if (!ushort.TryParse(tail[1..], out var parsed)) return null;
                port = parsed;
            }
            rest = inner;
        }
        else if (rest.Count(c => c == ':') == 1)
        {
            var colon = rest.IndexOf(':');
            if (!ushort.TryParse(rest[(colon + 1)..], out var parsed)) return null;
            port = parsed;
            rest = rest[..colon];
        }
        static bool Allowed(char c) => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' or ':' or '%';
        if (rest.Length == 0 || rest.StartsWith('-') || !rest.All(Allowed)) return null;
        if (!(rest.Contains('.') || rest.Contains(':') || rest == "localhost" || bareNames)) return null;
        if (port == 0) return null;
        return new QuickConnectTarget { Username = username, Host = rest, Port = port ?? 22 };
    }

    /// What the omnibox and the tab show: `user@host`, and the port when it is not the default.
    public string Label
    {
        get
        {
            var user = Username is null ? "" : Username + "@";
            var host = Host.Contains(':') ? $"[{Host}]" : Host;
            var defaultPort = Kind == TargetKind.Telnet ? HostRecordExtensions.DefaultTelnetPort : (ushort)22;
            return $"{user}{host}{(Port == defaultPort ? "" : $":{Port}")}";
        }
    }

    /// The line to connect with again from the Logs. It never holds the key path.
    public string Command
    {
        get
        {
            var host = Host.Contains(':') ? $"[{Host}]" : Host;
            switch (Kind)
            {
                case TargetKind.Telnet:
                    return Port == HostRecordExtensions.DefaultTelnetPort ? $"telnet {host}" : $"telnet {host} {Port}";
                case TargetKind.Mosh:
                    return $"mosh {Label}";
            }
            var words = new List<string>();
            if (AgentForwarding) words.Add("-A");
            if (Jumps.Count > 0) words.AddRange(["-J", string.Join(',', Jumps.Select(j => j.Label))]);
            return words.Count == 0 ? Label : "ssh " + string.Join(' ', words.Append(Label));
        }
    }

    /// The core's details for connecting without a saved host. With no user typed, the PC's
    /// user name is used, as `ssh` does.
    public DirectConnection Direct(string defaultUser, string? privateKey, string[]? jumpHostIds = null) => new(
        Host: Host, Port: Port, Username: Username ?? defaultUser, Password: null, PrivateOpenssh: privateKey,
        Passphrase: null, KeepaliveSecs: null, JumpHostIds: jumpHostIds ?? [], AgentForwarding: AgentForwarding);

    public TelnetConnection Telnet => new(Host, Port);

    /// The saved hosts the `-J` entries name, in order: one with that address and port, and
    /// that user when one is given; a saved host's label also counts. The error names the
    /// entry no saved host matches.
    public (string[]? Ids, string? Problem) JumpHostIds(IEnumerable<HostRecord> hosts, Func<HostRecord, string?> username)
    {
        var ordered = hosts.Where(h => h.Id is not null).OrderBy(h => h.Label, NaturalComparer.Instance).ToList();
        var ids = new List<string>();
        foreach (var jump in Jumps)
        {
            bool UserMatches(HostRecord h) => jump.Username is null || jump.Username == username(h);
            var match = ordered.FirstOrDefault(h => string.Equals(h.Address, jump.Host, StringComparison.OrdinalIgnoreCase)
                    && h.Port == jump.Port && UserMatches(h))
                ?? ordered.FirstOrDefault(h => string.Equals(h.Label, jump.Host, StringComparison.OrdinalIgnoreCase)
                    && (jump.Port == 22 || h.Port == jump.Port) && UserMatches(h));
            if (match is null)
                return (null, "Jump hosts must be saved hosts, so that each signs in with its own credentials. "
                    + $"No saved host is {jump.Label}. Save it as a host, then connect again.");
            ids.Add(match.ItemId());
        }
        return (ids.ToArray(), null);
    }
}
