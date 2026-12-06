using NetKitty.Core.Ffi;

namespace NetKitty.Logic.Terminal;

/// What sessions read from the vault: hosts, serial hosts, groups, identities and
/// snippets, straight from the core, so the terminal does not depend on the vault area's
/// model. Each read lists afresh; the lists are small and the core keeps them in memory.
public class SessionVault
{
    readonly Func<NetKittyCore?> core;

    public SessionVault(Func<NetKittyCore?> core) => this.core = core;

    protected virtual NetKittyCore? Core => core();

    public virtual IReadOnlyList<HostRecord> Hosts() => Try(c => c.ListHosts()) ?? [];
    public virtual IReadOnlyList<SerialHostRecord> SerialHosts() => Try(c => c.ListSerialHosts()) ?? [];
    public virtual IReadOnlyList<GroupRecord> Groups() => Try(c => c.ListGroups()) ?? [];
    public virtual IReadOnlyList<IdentityRecord> Identities() => Try(c => c.ListIdentities()) ?? [];
    public virtual IReadOnlyList<SnippetRecord> Snippets() => Try(c => c.ListSnippets()) ?? [];

    public HostRecord? Host(string? id) => id is null ? null : Hosts().FirstOrDefault(h => h.Id == id);
    public SerialHostRecord? SerialHost(string? id) => id is null ? null : SerialHosts().FirstOrDefault(h => h.Id == id);

    /// The host's own identity, else the nearest group's default, as the core resolves it.
    public IdentityRecord? ResolvedIdentity(HostRecord host)
    {
        var identities = Identities();
        IdentityRecord? Identity(string? id) => id is null ? null : identities.FirstOrDefault(i => i.Id == id);
        if (Identity(host.IdentityId) is { } own) return own;
        var groups = Groups();
        var seen = new HashSet<string>();
        var groupId = host.GroupId;
        while (groupId is not null && seen.Add(groupId) && groups.FirstOrDefault(g => g.Id == groupId) is { } group)
        {
            if (Identity(group.DefaultIdentityId) is { } inherited) return inherited;
            groupId = group.ParentId;
        }
        return null;
    }

    /// The route to a host as the vault stands now.
    public ConnectionRoute Route(string[]? jumpIds, string? destinationId, HostProxyRecord? proxy)
    {
        var hosts = Hosts();
        return ConnectionRoute.Resolve(jumpIds ?? [], destinationId, proxy,
            id => hosts.FirstOrDefault(h => h.Id == id), host => ResolvedIdentity(host) is not null);
    }

    T? Try<T>(Func<NetKittyCore, T> read) where T : class
    {
        if (Core is not { } c) return null;
        try { return read(c); }
        catch (Exception) { return null; } // locked: nothing to show
    }
}

/// The jump hosts in front of a host, in the order they are dialled, as `HostRoute` on the
/// Mac (which the vault area also ports for the inspector). It works the route out as the
/// core does: the first jump host's own jump hosts go in front of it, and a loop, a missing
/// host or more than eight hops make the route invalid.
public sealed record ConnectionRoute
{
    public sealed record Hop(string HostId, string Label, string Address, ushort Port);

    /// A place on the route: the proxy, a jump host by its index, or the destination.
    public abstract record Point
    {
        public sealed record Proxy : Point;
        public sealed record Jump(int Index) : Point;
        public sealed record Destination : Point;
    }

    public const int MaxHops = 8;

    public IReadOnlyList<Hop> Hops { get; init; } = [];
    /// The proxy the first connection goes through: the host's own, or the first jump
    /// host's when it has none.
    public HostProxyRecord? Proxy { get; init; }
    /// Why the core would refuse this route, in a sentence.
    public string? Problem { get; init; }

    public static readonly ConnectionRoute Direct = new();

    public bool IsDirect => Hops.Count == 0 && Proxy is null;

    public static ConnectionRoute Resolve(
        IReadOnlyList<string> jumpIds, string? destinationId, HostProxyRecord? proxy,
        Func<string, HostRecord?> host, Func<HostRecord, bool> hasIdentity)
    {
        var seen = destinationId is null ? new List<string>() : [destinationId];
        var records = new List<HostRecord>();

        string? Walk(IReadOnlyList<string> ids)
        {
            for (var position = 0; position < ids.Count; position++)
            {
                var id = ids[position];
                if (host(id) is not { } record) return $"Jump host {position + 1} no longer exists.";
                if (seen.Contains(id)) return $"The route goes through “{record.Label}” twice, so it loops.";
                seen.Add(id);
                if (position == 0 && record.JumpHostIds is { Length: > 0 } && Walk(record.JumpHostIds) is { } problem) return problem;
                records.Add(record);
                if (records.Count > MaxHops) return $"A route can have at most {MaxHops} jump hosts.";
            }
            return null;
        }

        var problem = Walk(jumpIds);
        if (problem is null && records.FirstOrDefault(r => !hasIdentity(r)) is { } lonely)
            problem = $"Jump host “{lonely.Label}” has no username. Give it credentials first.";
        return new ConnectionRoute
        {
            Problem = problem,
            Hops = records.Take(MaxHops).Select(r => new Hop(r.Id ?? "", r.Label, r.Address, r.Port)).ToList(),
            Proxy = proxy ?? records.FirstOrDefault()?.Proxy,
        };
    }

    /// Who is asking, for a host key or sign-in question: `jumpIndex` null is the destination,
    /// and 0 the first hop dialled.
    public string Name(uint? jumpIndex, string destination)
    {
        if (jumpIndex is not { } index) return destination;
        var position = (int)index;
        var label = position < Hops.Count ? $" · {Hops[position].Label}" : "";
        return $"Jump host {position + 1}{label}";
    }

    /// The point a failure belongs to.
    public static Point? PointOf(Exception error) => error switch
    {
        CoreException.JumpHostFailed e => new Point.Jump((int)e.@hopIndex),
        CoreException.ProxyFailed => new Point.Proxy(),
        CoreException.HostKeyChanged e => e.@presented.JumpIndex is { } jump ? new Point.Jump((int)jump) : new Point.Destination(),
        _ => null,
    };
}
