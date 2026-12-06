using NetKitty.Core.Ffi;

namespace NetKitty.Logic.Terminal;

/// How the app reaches a saved host, as `HostProtocol` on the Mac. The core stores `ssh`
/// (or nothing), `telnet` or `mosh`; any other value came from a newer version and is kept.
public readonly record struct HostProtocol(string? Other)
{
    public static readonly HostProtocol Ssh = new(null);
    public static readonly HostProtocol Telnet = new("telnet");
    public static readonly HostProtocol Mosh = new("mosh");

    public static HostProtocol FromStored(string? stored) => stored switch
    {
        null or "" or "ssh" => Ssh,
        _ => new HostProtocol(stored),
    };

    public string? Stored => Other;
    public bool IsSsh => Other is null;
    public bool IsTelnet => Other == "telnet";
    public bool IsMosh => Other == "mosh";
    public bool IsUnknown => Other is not null && !IsTelnet && !IsMosh;

    public string Title => Other switch { null => "SSH", "telnet" => "Telnet", "mosh" => "Mosh", var o => $"{o} (not known here)" };

    /// The card's subtitle and the Logs column: lower case, as Termius writes "ssh".
    public string Short => Other ?? "ssh";

    public const ushort DefaultTelnetPort = 23;
}

public static class HostProtocolExtensions
{
    public static HostProtocol Protocol(this HostRecord host) => HostProtocol.FromStored(host.Protocol);

    public static ushort EffectiveTelnetPort(this HostRecord host) => host.TelnetPort ?? HostProtocol.DefaultTelnetPort;

    /// "Telnet example.com:2323", "Mosh …", or "SSH example.com:22", for the connection screen.
    public static string ConnectionSummary(this HostRecord host)
    {
        var protocol = host.Protocol();
        if (protocol.IsTelnet) return $"Telnet {host.Address}:{host.EffectiveTelnetPort()}";
        if (protocol.IsMosh) return $"Mosh {host.Address}, started over SSH on {host.Port}";
        return $"SSH {host.Address}:{host.Port}";
    }
}

/// Mosh on Windows. The core starts `mosh-server` over SSH, and then `mosh-client` has to
/// run here in a pseudo-terminal. There is no maintained native Windows build of
/// mosh-client, so NetKitty for Windows does not run Mosh: a Mosh host says so when it
/// connects, and SSH works for the same host. NOT APPLICABLE ON WINDOWS.
public static class MoshOnWindows
{
    public const string Unavailable =
        "Mosh isn’t available in NetKitty for Windows: there is no mosh-client for Windows it can run. " +
        "Switch this host to SSH in its settings to connect.";
}
